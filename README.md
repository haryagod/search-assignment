# Sales content search

Search index for a sales-enablement library: playbooks, battlecards, case studies, decks, one-pagers, FAQs, training
modules and call notes. It runs keyword search (BM25) and semantic search (vectors) in one OpenSearch query, applies
permissions, and I measured the ranking against a set of judged queries.

Stack: OpenSearch 3 in Docker, the embedding model (`all-MiniLM-L6-v2`) running inside OpenSearch, and an ASP.NET Core
Web API on .NET 10. There's no frontend; use Swagger UI to try it.



## Repository layout

```
docker-compose.yml          OpenSearch + Dashboards
data/docs.json              64 sample documents
eval/queries.json           21 judged queries
opensearch/                 index mapping, ingest and search pipelines
src/SearchApi/              the API
  Program.cs, Startup.cs    host and startup
  Controllers/              search, suggest, health, admin
  Chunking/                 chunker
  Embeddings/               model setup in OpenSearch
  Indexing/                 re-index + alias swap
  Search/                   hybrid search, filters, facets, autocomplete
  Evaluation/               MRR / nDCG and the evaluation runner
tests/SearchApi.Tests/      unit tests
docs/                       architecture diagram
```


## The problem

Reps search quickly and in their own words, usually in the middle of a deal. Some typical searches:

- "customer says we're too expensive": the training that answers this never uses those words
- "how do we beat Vantrel on exterior jobs": a competitor name, so exact matching matters
- "TCO of a floor coating", "where's the SDS": acronyms that documents sometimes spell out and sometimes don't
- "latest AquaShield deck": there are two decks, and sending last year's one is a real mistake

So the search has to match on meaning and on exact words, put current and widely used content first, never show
someone a document they're not allowed to see (internal pricing, drafts, archived versions), and support facets and
autocomplete.

I made up the sample data in `data/docs.json`: 64 documents for a fictional paint manufacturer, Lumora Paints, which
sells to contractors, dealers, developers, hotels, hospitals and warehouses. Some traps are in there on purpose:

- an old and a new version of the same deck and battlecard
- archived price lists
- drafts
- documents only sales leadership may see
- a German product sheet for EMEA
- acronyms used inconsistently

## Architecture
The diagram's source is also in [docs/architecture.mmd](docs/architecture.mmd).

Indexing: the API splits each document into chunks of about 150 words, copies the document's metadata onto each
chunk and bulk-loads them into a new index. The ingest pipeline embeds every chunk on the way in. When the index is
complete, the `content` alias is switched over to it.

Search: one `hybrid` query with a BM25 sub-query and a `neural` sub-query, both filtered to what the user is allowed to
see plus any selected facets. The search pipeline normalizes the two scores and combines them. The response has one hit
per document (its best chunk), a highlighted snippet and facet counts.

## Why OpenSearch

- Keyword search, k-NN and hybrid scoring all run in one engine and one query. With a separate vector database I would
  have to keep two stores in sync, apply permissions twice and merge results in the app.
- The embedding model runs inside the cluster (ML Commons), so the app only sends text. The same model embeds
  documents at index time and queries at search time. In production it can be swapped for a remote model (Bedrock or
  SageMaker) through a connector without touching the app.
- Filters are applied before the k-NN search, so a user with few permissions still gets their k best matches, rather
  than k matches with most of them filtered out afterwards.
- There's a managed version, Amazon OpenSearch Service, with the security plugin and fine-grained access control.

## Running it

You need Docker Desktop (give it at least 4 GB of memory) and the [.NET 10 SDK](https://dotnet.microsoft.com/download)
(check with `dotnet --version`).

**1. Start OpenSearch** from the repo root:

```bash
docker compose up -d
curl http://localhost:9200      # returns cluster info after ~30 seconds
```

If OpenSearch exits complaining about `vm.max_map_count` (Docker Desktop on Windows), run
`wsl -d docker-desktop sysctl -w vm.max_map_count=262144` and start it again.

**2. Run the API.** From the repo root:

```bash
dotnet run --project src/SearchApi
```

It restores packages, builds, and starts on http://localhost:5001. Leave it running and use a second terminal for the
next steps. Swagger UI is at http://localhost:5001/swagger. Stop it with Ctrl+C.

Or in Visual Studio: open `search-assignment.slnx`

**3. Build the index** (in the second terminal):

```bash
curl -X POST http://localhost:5001/admin/reindex
```

The first run registers the embedding model in OpenSearch, which downloads ~90 MB and takes a minute or two. After
that a re-index takes under a second. `GET http://localhost:5001/health` should now show 92 indexed chunks.

**4. Search.** Some requests to try:

```bash
# semantic: finds the call notes and the price objection training
curl -X POST http://localhost:5001/search -H "Content-Type: application/json" \
  -d '{"query": "customer says we are too expensive", "user": {"groups": ["all-sales"]}}'

# permissions: a distributor doesn't get the internal discount matrix, the pricing FAQ or drafts
curl -X POST http://localhost:5001/search -H "Content-Type: application/json" \
  -d '{"query": "discount approval pricing", "user": {"groups": ["distributors"]}}'

# facets (OR within a field, AND across fields)
curl -X POST http://localhost:5001/search -H "Content-Type: application/json" \
  -d '{"query": "price objection", "filters": {"content_type": ["training", "playbook"]}, "user": {"groups": ["all-sales"]}, "size": 5}'

# autocomplete
curl "http://localhost:5001/suggest?q=aquashield%20de&groups=all-sales"

# relevance evaluation
curl -X POST http://localhost:5001/admin/evaluate
```

The same requests are in [src/SearchApi/SearchApi.http](src/SearchApi/SearchApi.http).

`dotnet test` runs the unit tests (metrics, chunking, validation). They don't need OpenSearch.

Settings are in [appsettings.json](src/SearchApi/appsettings.json). Any of them can be overridden with environment
variables, e.g. `OpenSearch__Url=https://my-domain.eu-west-1.es.amazonaws.com`.

## API

| Endpoint | |
|---|---|
| `POST /search` | Body: `query`, `user.groups`, optional `filters` (`content_type`, `products`, `industries`, `personas`, `sales_stage`, `region`, `language`), `page`, `size`. Returns one result per document (title, type, summary, snippet, score, date), total documents, facets and time taken. |
| `GET /suggest?q=…&groups=…` | Title autocomplete, same permissions as search |
| `GET /health` | API and OpenSearch status, number of indexed chunks |
| `POST /admin/reindex` | Rebuild the index from `data/docs.json` without downtime |
| `POST /admin/evaluate` | Run the judged queries and report the metrics |
| `POST /admin/chunks/preview` | Show how a document would be chunked |

Errors use the standard problem details format: 400 with field errors, 503 before the first re-index, and 502 or 504
when OpenSearch fails or times out.

## Design notes

### Chunking

Documents are split on paragraph boundaries into chunks of at most 150 words, with a 30-word overlap between
consecutive chunks. The main reason is the model: MiniLM reads at most 256 tokens (about 190 words) and silently drops
the rest, so embedding whole documents would leave most of a long playbook out of semantic search. Smaller chunks also
give better snippets.

Each chunk carries a copy of the document's metadata so filters and permissions work per chunk. The text that gets
embedded is title + chunk, so a chunk from the middle of the hospital playbook still "knows" it's about hospitals.
Results are collapsed on `doc_id` (one hit per document), and facets count documents, not chunks.

### Analysis and synonyms

The mapping is explicit with `dynamic: strict`. Text fields use the standard tokenizer, lowercase and an English stemmer.
A `synonym_graph` filter runs at search time only: ROI / return on investment, TCO / total cost of ownership, VOC,
SDS / safety data sheet / MSDS, POC / proof of concept / pilot, QBR / quarterly business review. Because it's search-time
only, I can change the synonyms without re-indexing. Facet fields are `keyword`.

### Ranking

The keyword side searches `title^3`, `summary^2` and the chunk text. The BM25 score is multiplied by:

- freshness: a Gaussian decay on `updated_at`, full score for 30 days and about half after a year
- popularity: `log2p(view_count)`, so 4,000 views counts for about 1.4x as much as 400, not 10x

That's what puts the 2026 AquaShield deck above the 2025 one, even though the old deck has about seven times the views
(2,930 vs 420). I didn't add boosts to the vector side.

The search pipeline normalizes both scores with min-max and takes a weighted mean, 0.6 keyword / 0.4 vector. I picked
the weights from the evaluation below.

### Permissions

Every query, autocomplete included, filters on `status: approved` and on `allowed_groups` matching the user's groups.
In this demo the caller passes the groups in the request. In a real deployment they'd come from the user's token. The
queries are built as JSON objects rather than strings, so the query text can't change the structure of the query.

### Re-indexing

Each re-index creates a new index (`content-yyyyMMdd-HHmmssfff`), fills and refreshes it, then moves the `content`
alias in one `_aliases` call. Searches use the old index until the switch. If something fails, the half-built index is
deleted and the alias doesn't move. The previous index is kept for rollback and older ones are deleted.

I put the indexer in the API as `POST /admin/reindex` so the whole thing is one project to run. In production indexing
would be a separate worker driven by changes in the source systems, and `/admin` would require authentication.

## Relevance evaluation

[eval/queries.json](eval/queries.json) has 21 questions a rep might ask, each with graded relevant documents (2 = the
answer, 1 = useful). Some depend on exact words (product names, acronyms) and some are paraphrases with no words in
common with the answer. `POST /admin/evaluate` runs every query as an `all-sales` user three ways (keyword only,
semantic only, hybrid), through the same code and filters as `/search`, and reports two metrics:

- MRR@10 (mean reciprocal rank): how quickly does the rep hit something useful? First result useful = 1, second = 0.5,
  third = 0.33, and so on, averaged over all queries.
- nDCG@5 (normalized discounted cumulative gain): how good is the top 5 as a whole? The best answers should be at the
  top, and useful documents shouldn't be missing. 1 means the top 5 is in the best possible order.

With the current settings:

| Search | MRR@10 | nDCG@5 |
|---|---:|---:|
| Keyword (BM25 + boosts) | 0.917 | 0.801 |
| Semantic (vectors) | 0.881 | 0.705 |
| Hybrid (0.6 / 0.4) | **0.968** | **0.865** |

Keyword and semantic each fail on different queries, and hybrid fixes most of them:

- keyword does badly on "customer says we're too expensive" (nDCG@5 0.28) and "paint peeling and blistering on an
  outside wall" (0.40)
- semantic does badly on "get our products specified by housebuilders" (0.27) and "total cost of ownership of a floor
  coating" (0.35)

### Tuning

| Change | MRR@10 | nDCG@5 |
|---|---:|---:|
| Weights 0.4 / 0.6 | 0.964 | 0.818 |
| + QBR synonym | 0.964 | 0.836 |
| Weights 0.6 / 0.4 | 0.968 | 0.865 |

I tried keyword weights from 0.1 to 0.9. 0.6 scored best, but anything from 0.5 to 0.9 was within 0.02, so it mostly
says "lean towards keyword". 21 queries judged by me is a small set; real rep queries would be the next step.

Weakest query: "contractor says the paint covers less than the tin says" (nDCG@5 0.31).

