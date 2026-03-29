namespace LineAIAssistant.Services;

public sealed class LineApiCircuitOpenException : Exception
{
    public LineApiCircuitOpenException(string circuitKey, DateTimeOffset reopenAtUtc)
        : base($"LINE API circuit '{circuitKey}' is open until {reopenAtUtc:O}.")
    {
        CircuitKey = circuitKey;
        ReopenAtUtc = reopenAtUtc;
    }

    public string CircuitKey { get; }

    public DateTimeOffset ReopenAtUtc { get; }
}