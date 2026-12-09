using SearchApi.Evaluation;

namespace SearchApi.Tests;

public class RelevanceMetricsTests
{
    private static readonly Dictionary<string, int> Grades = new() { ["answer"] = 2, ["useful"] = 1 };

    [Fact]
    public void ReciprocalRank_is_one_over_the_rank_of_the_first_relevant_result()
    {
        Assert.Equal(1.0 / 3, RelevanceMetrics.ReciprocalRank(["x", "y", "useful", "answer"], Grades));
    }

    [Fact]
    public void ReciprocalRank_is_zero_when_nothing_relevant_is_returned()
    {
        Assert.Equal(0, RelevanceMetrics.ReciprocalRank(["x", "y"], Grades));
    }

    [Fact]
    public void Ndcg_is_one_for_the_ideal_order()
    {
        Assert.Equal(1.0, RelevanceMetrics.Ndcg(["answer", "useful", "x"], Grades, k: 5), precision: 10);
    }

    [Fact]
    public void Ndcg_matches_a_hand_calculation()
    {
        // DCG  = 0/log2(2) + 2/log2(3) + 1/log2(4) = 1.2619 + 0.5 = 1.7619
        // IDCG = 2/log2(2) + 1/log2(3)             = 2 + 0.6309  = 2.6309
        Assert.Equal(1.7619 / 2.6309, RelevanceMetrics.Ndcg(["x", "answer", "useful"], Grades, k: 5), precision: 3);
    }

    [Fact]
    public void Ndcg_ignores_results_below_the_cutoff()
    {
        // k = 1: got grade 1, best possible was 2
        Assert.Equal(0.5, RelevanceMetrics.Ndcg(["useful", "answer"], Grades, k: 1), precision: 10);
        Assert.Equal(0, RelevanceMetrics.Ndcg(["x", "answer"], Grades, k: 1));
    }

    [Fact]
    public void Ndcg_is_zero_when_nothing_is_judged_relevant()
    {
        Assert.Equal(0, RelevanceMetrics.Ndcg(["x"], new Dictionary<string, int>(), k: 5));
    }
}
