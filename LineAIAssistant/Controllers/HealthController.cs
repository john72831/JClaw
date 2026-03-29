using LineAIAssistant.Repositories;
using LineAIAssistant.Services;
using Microsoft.AspNetCore.Mvc;

namespace LineAIAssistant.Controllers;

[ApiController]
[Route("health")]
public sealed class HealthController : ControllerBase
{
    private readonly CopilotAssistantService _assistantService;
    private readonly LineApiResiliencePolicy _lineApiResiliencePolicy;
    private readonly TaskRepository _taskRepository;

    public HealthController(
        CopilotAssistantService assistantService,
        LineApiResiliencePolicy lineApiResiliencePolicy,
        TaskRepository taskRepository)
    {
        _assistantService = assistantService;
        _lineApiResiliencePolicy = lineApiResiliencePolicy;
        _taskRepository = taskRepository;
    }

    [HttpGet]
    public async Task<IActionResult> Get(CancellationToken cancellationToken)
    {
        var databaseHealthy = await _taskRepository.CheckHealthAsync(cancellationToken);
        var assistantReady = _assistantService.IsReady;
        var lineApiCircuits = _lineApiResiliencePolicy.GetCircuitSnapshots();
        var hasOpenLineApiCircuit = lineApiCircuits.Any(snapshot => string.Equals(snapshot.State, "open", StringComparison.OrdinalIgnoreCase));

        return Ok(new
        {
            Status = databaseHealthy && assistantReady && !hasOpenLineApiCircuit ? "ok" : "degraded",
            Timestamp = DateTimeOffset.UtcNow,
            DatabaseHealthy = databaseHealthy,
            AssistantReady = assistantReady,
            AssistantConnectionState = _assistantService.ConnectionState.ToString(),
            LineApiCircuits = lineApiCircuits
        });
    }
}