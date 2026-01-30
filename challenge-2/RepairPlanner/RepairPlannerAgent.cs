using System.Text.Json;
using System.Text.Json.Serialization;
using Azure.AI.Projects;
using Azure.AI.Projects.OpenAI;
using Microsoft.Agents.AI;
using Microsoft.Extensions.Logging;
using RepairPlanner.Models;
using RepairPlanner.Services;

namespace RepairPlanner;

/// <summary>
/// Main agent that orchestrates repair planning for diagnosed faults.
/// Uses the Microsoft Foundry Agents SDK to invoke an LLM agent.
/// </summary>
public sealed class RepairPlannerAgent(
    AIProjectClient projectClient,
    CosmosDbService cosmosDb,
    IFaultMappingService faultMapping,
    string modelDeploymentName,
    ILogger<RepairPlannerAgent> logger) : IAsyncDisposable
{
    private const string AgentName = "RepairPlannerAgent";
    
    private const string AgentInstructions = """
        You are a Repair Planner Agent for tire manufacturing equipment.
        Your job is to generate a comprehensive repair plan and work order based on a diagnosed fault.
        
        You will receive:
        1. A diagnosed fault with machine ID, fault type, and severity
        2. Required skills for the repair
        3. Available technicians with their skills
        4. Required parts and inventory status
        
        Generate a detailed repair plan with:
        - Sequential repair tasks (numbered 1, 2, 3...)
        - Estimated duration for each task in minutes (integer, e.g., 90 not "90 minutes")
        - Required skills for each task
        - Safety notes for hazardous steps
        - Parts needed and quantities
        
        Return ONLY a valid JSON object matching this schema:
        {
          "workOrderNumber": "string",
          "machineId": "string",
          "title": "string",
          "description": "string",
          "type": "corrective" | "preventive" | "emergency",
          "priority": "critical" | "high" | "medium" | "low",
          "status": "open",
          "assignedTo": "technician_id_or_null",
          "estimatedDuration": integer (minutes, e.g., 120),
          "tasks": [
            {
              "sequence": 1,
              "title": "string",
              "description": "string",
              "estimatedDurationMinutes": integer,
              "requiredSkills": ["skill1", "skill2"],
              "safetyNotes": "string",
              "toolsRequired": ["tool1"],
              "partsRequired": ["PART-123"]
            }
          ],
          "partsUsed": [
            {
              "partId": "string",
              "partNumber": "string",
              "quantity": integer,
              "usageNotes": "string"
            }
          ],
          "notes": "string"
        }
        
        CRITICAL REQUIREMENTS:
        - All duration fields must be integers representing minutes
        - tasks must be an array ordered by sequence number
        - Assign the most qualified available technician if one is provided
        - Return ONLY valid JSON, no markdown, no code blocks, no explanations
        - Ensure all required fields are present
        """;

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNameCaseInsensitive = true,
        NumberHandling = JsonNumberHandling.AllowReadingFromString,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull
    };

    /// <summary>
    /// Ensures the agent version exists in Azure AI Foundry.
    /// </summary>
    public async Task EnsureAgentVersionAsync(CancellationToken cancellationToken = default)
    {
        try
        {
            logger.LogInformation("Creating/updating agent version: {AgentName}", AgentName);

            var definition = new PromptAgentDefinition(model: modelDeploymentName)
            {
                Instructions = AgentInstructions
            };

            await projectClient.Agents.CreateAgentVersionAsync(
                AgentName,
                new AgentVersionCreationOptions(definition),
                cancellationToken);

            logger.LogInformation("Agent version ensured successfully");
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "Failed to create/update agent version");
            throw;
        }
    }

    /// <summary>
    /// Main orchestration method: takes a diagnosed fault and generates a work order.
    /// </summary>
    public async Task<WorkOrder> PlanAndCreateWorkOrderAsync(
        DiagnosedFault fault,
        CancellationToken cancellationToken = default)
    {
        if (fault == null)
            throw new ArgumentNullException(nameof(fault));

        logger.LogInformation(
            "Planning repair for fault {FaultType} on machine {MachineId}",
            fault.FaultType,
            fault.MachineId);

        try
        {
            // Step 1: Get required skills and parts for this fault type
            var requiredSkills = faultMapping.GetRequiredSkills(fault.FaultType);
            var requiredPartNumbers = faultMapping.GetRequiredParts(fault.FaultType);

            logger.LogInformation(
                "Fault {FaultType} requires skills: {Skills}",
                fault.FaultType,
                string.Join(", ", requiredSkills));

            // Step 2: Query available technicians and parts
            var availableTechnicians = await cosmosDb.GetTechniciansBySkillsAsync(
                requiredSkills.ToList(),
                cancellationToken);

            var availableParts = requiredPartNumbers.Count > 0
                ? await cosmosDb.GetPartsByNumbersAsync(requiredPartNumbers.ToList(), cancellationToken)
                : new List<Part>();

            logger.LogInformation(
                "Found {TechnicianCount} technicians and {PartCount} parts",
                availableTechnicians.Count,
                availableParts.Count);

            // Step 3: Build context for the LLM agent
            var technicianContext = BuildTechnicianContext(availableTechnicians);
            var partsContext = BuildPartsContext(availableParts);

            var prompt = BuildAgentPrompt(fault, requiredSkills, requiredPartNumbers, technicianContext, partsContext);

            // Step 4: Invoke the Foundry Agent
            var agent = projectClient.GetAIAgent(name: AgentName);
            var response = await agent.RunAsync(prompt, thread: null, options: null, cancellationToken);
            
            if (response == null)
            {
                throw new InvalidOperationException("Agent returned null response");
            }

            var agentResponse = response.Text ?? "";
            logger.LogDebug("Agent response: {Response}", agentResponse);

            // Step 5: Parse JSON response
            var workOrder = ParseAgentResponse(agentResponse, fault, availableTechnicians);

            // Step 6: Save to Cosmos DB
            var savedWorkOrder = await cosmosDb.CreateWorkOrderAsync(workOrder, cancellationToken);

            logger.LogInformation(
                "Successfully created work order {WorkOrderNumber} for machine {MachineId}",
                savedWorkOrder.WorkOrderNumber,
                fault.MachineId);

            return savedWorkOrder;
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "Error planning repair for fault {FaultType}", fault.FaultType);
            throw;
        }
    }

    /// <summary>
    /// Builds context string about available technicians.
    /// </summary>
    private static string BuildTechnicianContext(List<Technician> technicians)
    {
        if (technicians.Count == 0)
            return "No technicians available.";

        var lines = new List<string> { "Available Technicians:" };
        foreach (var tech in technicians.Take(5))
        {
            lines.Add(
                $"- {tech.Name} (ID: {tech.Id}, Skills: {string.Join(", ", tech.Skills)}, " +
                $"Experience: {tech.YearsOfExperience} years, Current Assignments: {tech.CurrentAssignments})");
        }

        if (technicians.Count > 5)
            lines.Add($"... and {technicians.Count - 5} more technicians");

        return string.Join("\n", lines);
    }

    /// <summary>
    /// Builds context string about available parts.
    /// </summary>
    private static string BuildPartsContext(List<Part> parts)
    {
        if (parts.Count == 0)
            return "No required parts available in inventory.";

        var lines = new List<string> { "Available Parts:" };
        foreach (var part in parts)
        {
            lines.Add(
                $"- {part.PartNumber}: {part.Name} (In Stock: {part.QuantityInStock}, " +
                $"Cost: ${part.UnitCost}, Lead Time: {part.LeadTimeInDays} days)");
        }

        return string.Join("\n", lines);
    }

    /// <summary>
    /// Builds the complete prompt for the LLM agent.
    /// </summary>
    private static string BuildAgentPrompt(
        DiagnosedFault fault,
        IReadOnlyList<string> requiredSkills,
        IReadOnlyList<string> requiredParts,
        string technicianContext,
        string partsContext)
    {
        return $"""
            Diagnosed Fault:
            - Machine ID: {fault.MachineId}
            - Machine Name: {fault.MachineName}
            - Fault Type: {fault.FaultType}
            - Severity: {fault.Severity}
            - Description: {fault.Description}
            - Confidence: {fault.Confidence:P}
            
            Required Skills:
            {string.Join(", ", requiredSkills)}
            
            Required Part Numbers:
            {(requiredParts.Count > 0 ? string.Join(", ", requiredParts) : "None")}
            
            {technicianContext}
            
            {partsContext}
            
            Generate a comprehensive repair plan for this fault.
            Assign the best available technician based on skills and experience.
            Include all necessary tasks, tools, and safety considerations.
            """;
    }

    /// <summary>
    /// Parses the JSON response from the LLM agent into a WorkOrder object.
    /// </summary>
    private WorkOrder ParseAgentResponse(
        string response,
        DiagnosedFault fault,
        List<Technician> availableTechnicians)
    {
        try
        {
            // Try to extract JSON from the response (in case there's extra text)
            var jsonStart = response.IndexOf('{');
            var jsonEnd = response.LastIndexOf('}');

            if (jsonStart == -1 || jsonEnd == -1 || jsonEnd <= jsonStart)
            {
                throw new InvalidOperationException("No JSON object found in response");
            }

            var jsonStr = response[jsonStart..(jsonEnd + 1)];
            var parsed = JsonSerializer.Deserialize<WorkOrder>(jsonStr, JsonOptions)
                ?? throw new InvalidOperationException("Failed to deserialize work order");

            // Apply defaults and validation
            parsed.Id ??= Guid.NewGuid().ToString();
            parsed.MachineId = fault.MachineId;
            parsed.Status ??= "open";
            parsed.Type ??= DetermineFaultType(fault.Severity);
            parsed.Priority ??= fault.Severity.ToLower();

            // Validate and assign technician if not set
            if (string.IsNullOrWhiteSpace(parsed.AssignedTo) && availableTechnicians.Count > 0)
            {
                parsed.AssignedTo = availableTechnicians[0].Id;
                logger.LogInformation(
                    "Assigned technician {TechnicianName} to work order",
                    availableTechnicians[0].Name);
            }

            // Ensure estimatedDuration is positive
            if (parsed.EstimatedDuration <= 0)
            {
                parsed.EstimatedDuration = 60;
            }

            // Validate tasks
            if (parsed.Tasks != null && parsed.Tasks.Count > 0)
            {
                for (int i = 0; i < parsed.Tasks.Count; i++)
                {
                    var task = parsed.Tasks[i];
                    task.Sequence = i + 1;
                    if (task.EstimatedDurationMinutes <= 0)
                        task.EstimatedDurationMinutes = 30;
                }
            }

            logger.LogInformation("Successfully parsed work order from agent response");
            return parsed;
        }
        catch (JsonException ex)
        {
            logger.LogError(ex, "JSON parsing error: {Response}", response);
            throw new InvalidOperationException("Failed to parse agent response as JSON", ex);
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "Error parsing agent response");
            throw;
        }
    }

    /// <summary>
    /// Determines work order type based on fault severity.
    /// </summary>
    private static string DetermineFaultType(string severity)
    {
        return severity?.ToLower() switch
        {
            "critical" => "emergency",
            "high" => "corrective",
            _ => "corrective"
        };
    }

    /// <summary>
    /// Disposes resources.
    /// </summary>
    public async ValueTask DisposeAsync()
    {
        await cosmosDb.DisposeAsync();
    }
}
