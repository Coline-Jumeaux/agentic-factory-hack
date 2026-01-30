namespace RepairPlanner.Services;

/// <summary>
/// Service interface for mapping fault types to required skills and parts.
/// </summary>
public interface IFaultMappingService
{
    /// <summary>
    /// Gets the list of required skills for a given fault type.
    /// </summary>
    IReadOnlyList<string> GetRequiredSkills(string faultType);

    /// <summary>
    /// Gets the list of required part IDs for a given fault type.
    /// </summary>
    IReadOnlyList<string> GetRequiredParts(string faultType);
}
