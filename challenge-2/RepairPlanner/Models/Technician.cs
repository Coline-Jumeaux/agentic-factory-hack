using System.Text.Json.Serialization;
using Newtonsoft.Json;

namespace RepairPlanner.Models;

/// <summary>
/// Represents a technician available to perform repairs.
/// Fetched from Cosmos DB during repair planning.
/// </summary>
public sealed class Technician
{
    [JsonPropertyName("id")]
    [JsonProperty("id")]
    public string Id { get; set; } = string.Empty;

    [JsonPropertyName("name")]
    [JsonProperty("name")]
    public string Name { get; set; } = string.Empty;

    [JsonPropertyName("department")]
    [JsonProperty("department")]
    public string Department { get; set; } = string.Empty;

    [JsonPropertyName("skills")]
    [JsonProperty("skills")]
    public List<string> Skills { get; set; } = new();

    [JsonPropertyName("availability")]
    [JsonProperty("availability")]
    public string Availability { get; set; } = "available"; // "available", "on-break", "off-duty"

    [JsonPropertyName("currentAssignments")]
    [JsonProperty("currentAssignments")]
    public int CurrentAssignments { get; set; }

    [JsonPropertyName("certifications")]
    [JsonProperty("certifications")]
    public List<string> Certifications { get; set; } = new();

    [JsonPropertyName("yearsOfExperience")]
    [JsonProperty("yearsOfExperience")]
    public int YearsOfExperience { get; set; }

    [JsonPropertyName("lastMaintenanceDate")]
    [JsonProperty("lastMaintenanceDate")]
    public DateTime? LastMaintenanceDate { get; set; }
}
