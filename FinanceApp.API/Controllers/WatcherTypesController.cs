using FinanceApp.API.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace FinanceApp.API.Controllers;

[ApiController]
[Route("api/watcher-types")]
[Authorize]
public class WatcherTypesController : ControllerBase
{
    private readonly IEnumerable<IWatcherEvaluator> _evaluators;

    public WatcherTypesController(IEnumerable<IWatcherEvaluator> evaluators)
    {
        _evaluators = evaluators;
    }

    [HttpGet]
    public ActionResult<IReadOnlyList<WatcherTypeDescriptor>> GetAll() =>
        Ok(_evaluators
            .Select(e => e.Descriptor)
            .OrderBy(d => d.Name)
            .ToList());
}
