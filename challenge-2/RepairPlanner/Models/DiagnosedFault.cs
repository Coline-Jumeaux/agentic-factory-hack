using System.Text.Json.Serialization;
using Newtonsoft.Json;

namespace RepairPlanner.Models;

/// <summary>
/// Represents a fault diagnosed by the Fault Diagnosis Agent.
/// This is the input to the Repair Planner Agent.
/// </summary>
public sealed class DiagnosedFault
{
    [JsonPropertyName("id")]
    [JsonProperty("id")]
    public string Id { get; set; } = string.Empty;

    [JsonPropertyName("machineId")]
    [JsonProperty("machineId")]
    public string MachineId { get; set; } = string.Empty;

    [JsonPropertyName("machineName")]
    [JsonProperty("machineName")]
    public string MachineName { get; set; } = string.Empty;

    [JsonPropertyName("faultType")]
    [JsonProperty("faultType")]
    public string FaultType { get; set; } = string.Empty;

    [JsonPropertyName("severity")]
    [JsonProperty("severity")]
    public string Severity { get; set; } = string.Empty; // "critical", "high", "medium", "low"

    [JsonPropertyName("description")]
    [JsonProperty("description")]
    public string Description { get; set; } = string.Empty;

    [JsonPropertyName("detectedAt")]
    [JsonProperty("detectedAt")]
    public DateTime DetectedAt { get; set; }

    [JsonPropertyName("confidence")]
    [JsonProperty("confidence")]
    public double Confidence { get; set; } // 0.0 to 1.0

    [JsonPropertyName("diagnosticData")]
    [JsonProperty("diagnosticData")]
    public Dictionary<string, object> DiagnosticData { get; set; } = new();
}
