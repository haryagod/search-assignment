using Microsoft.AspNetCore.Mvc;

namespace SearchApi.Controllers;

public static class ControllerExtensions
{
    public static ActionResult ValidationProblemFor(this ControllerBase controller, Dictionary<string, string[]> errors)
    {
        foreach (var (field, messages) in errors)
        {
            foreach (var message in messages)
                controller.ModelState.AddModelError(field, message);
        }

        return controller.ValidationProblem(controller.ModelState);
    }
}
