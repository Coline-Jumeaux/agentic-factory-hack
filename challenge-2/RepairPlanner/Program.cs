using Azure.Identity;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using RepairPlanner;
using RepairPlanner.Models;
using RepairPlanner.Services;

// === Configuration ===
var endpoint = Environment.GetEnvironmentVariable("AZURE_AI_PROJECT_ENDPOINT")
    ?? throw new InvalidOperationException("AZURE_AI_PROJECT_ENDPOINT environment variable not set");

var modelDeploymentName = Environment.GetEnvironmentVariable("MODEL_DEPLOYMENT_NAME")
    ?? throw new InvalidOperationException("MODEL_DEPLOYMENT_NAME environment variable not set");

var cosmosEndpoint = Environment.GetEnvironmentVariable("COSMOS_ENDPOINT")
    ?? throw new InvalidOperationException("COSMOS_ENDPOINT environment variable not set");

var cosmosKey = Environment.GetEnvironmentVariable("COSMOS_KEY")
    ?? throw new InvalidOperationException("COSMOS_KEY environment variable not set");

var cosmosDatabase = Environment.GetEnvironmentVariable("COSMOS_DATABASE_NAME")
    ?? throw new InvalidOperationException("COSMOS_DATABASE_NAME environment variable not set");

// === Dependency Injection ===
var services = new ServiceCollection();

// Logging
services.AddLogging(builder =>
    builder
        .ClearProviders()
        .AddConsole()
        .SetMinimumLevel(LogLevel.Information));

// Azure AI Foundry Client
services.AddSingleton(_ =>
    new Azure.AI.Projects.AIProjectClient(
        new Uri(endpoint),
        new DefaultAzureCredential()));

// Cosmos DB
services.AddSingleton(_ =>
    new CosmosDbOptions
    {
        Endpoint = cosmosEndpoint,
        Key = cosmosKey,
        DatabaseName = cosmosDatabase
    });

services.AddSingleton<CosmosDbService>();
services.AddSingleton<IFaultMappingService, FaultMappingService>();

// Repair Planner Agent
services.AddSingleton(provider =>
{
    var projectClient = provider.GetRequiredService<Azure.AI.Projects.AIProjectClient>();
    var cosmosDb = provider.GetRequiredService<CosmosDbService>();
    var faultMapping = provider.GetRequiredService<IFaultMappingService>();
    var logger = provider.GetRequiredService<ILogger<RepairPlannerAgent>>();

    return new RepairPlannerAgent(
        projectClient,
        cosmosDb,
        faultMapping,
        modelDeploymentName,
        logger);
});

var serviceProvider = services.BuildServiceProvider();

// === Main Workflow ===
try
{
    Console.WriteLine("=== Repair Planner Agent ===\n");

    // Get services
    var cosmosDb = serviceProvider.GetRequiredService<CosmosDbService>();
    var agent = serviceProvider.GetRequiredService<RepairPlannerAgent>();
    var logger = serviceProvider.GetRequiredService<ILogger<Program>>();

    logger.LogInformation("Starting Repair Planner Agent workflow");

    // Initialize Cosmos DB
    logger.LogInformation("Initializing Cosmos DB connection...");
    await cosmosDb.InitializeAsync();
    logger.LogInformation("✓ Cosmos DB initialized");

    // Ensure agent exists
    logger.LogInformation("Registering agent with Azure AI Foundry...");
    await agent.EnsureAgentVersionAsync();
    logger.LogInformation("✓ Agent registered");

    // Create sample diagnosed fault
    var fault = new DiagnosedFault
    {
        Id = Guid.NewGuid().ToString(),
        MachineId = "MACHINE-001",
        MachineName = "Tire Curing Press #1",
        FaultType = "curing_temperature_excessive",
        Severity = "high",
        Description = "Temperature sensor reading 185°C, exceeds safe limit of 180°C. Autoclave chamber is overheating.",
        DetectedAt = DateTime.UtcNow,
        Confidence = 0.92,
        DiagnosticData = new Dictionary<string, object>
        {
            { "current_temperature", 185.3 },
            { "safe_limit", 180 },
            { "temperature_trend", "rising" },
            { "sensor_id", "TEMP-SENSOR-001" }
        }
    };

    logger.LogInformation("Created sample diagnosed fault:");
    logger.LogInformation("  Machine: {MachineName} ({MachineId})", fault.MachineName, fault.MachineId);
    logger.LogInformation("  Fault Type: {FaultType}", fault.FaultType);
    logger.LogInformation("  Severity: {Severity}", fault.Severity);
    logger.LogInformation("  Description: {Description}", fault.Description);

    // Plan repair and create work order
    logger.LogInformation("\nPlanning repair...");
    var workOrder = await agent.PlanAndCreateWorkOrderAsync(fault);

    // Display results
    Console.WriteLine("\n=== GENERATED WORK ORDER ===\n");
    Console.WriteLine($"Work Order Number: {workOrder.WorkOrderNumber}");
    Console.WriteLine($"Machine ID: {workOrder.MachineId}");
    Console.WriteLine($"Title: {workOrder.Title}");
    Console.WriteLine($"Type: {workOrder.Type}");
    Console.WriteLine($"Priority: {workOrder.Priority}");
    Console.WriteLine($"Status: {workOrder.Status}");
    Console.WriteLine($"Assigned To: {workOrder.AssignedTo ?? "Unassigned"}");
    Console.WriteLine($"Estimated Duration: {workOrder.EstimatedDuration} minutes");
    Console.WriteLine($"Description: {workOrder.Description}");

    if (workOrder.Tasks.Count > 0)
    {
        Console.WriteLine($"\nRepair Tasks ({workOrder.Tasks.Count}):");
        foreach (var task in workOrder.Tasks.OrderBy(t => t.Sequence))
        {
            Console.WriteLine($"\n  Task {task.Sequence}: {task.Title}");
            Console.WriteLine($"    Duration: {task.EstimatedDurationMinutes} minutes");
            Console.WriteLine($"    Skills: {string.Join(", ", task.RequiredSkills)}");
            if (!string.IsNullOrWhiteSpace(task.SafetyNotes))
                Console.WriteLine($"    Safety: {task.SafetyNotes}");
        }
    }

    if (workOrder.PartsUsed.Count > 0)
    {
        Console.WriteLine($"\nParts Required ({workOrder.PartsUsed.Count}):");
        foreach (var part in workOrder.PartsUsed)
        {
            Console.WriteLine($"  - {part.PartNumber}: Qty {part.Quantity}");
            if (!string.IsNullOrWhiteSpace(part.UsageNotes))
                Console.WriteLine($"    {part.UsageNotes}");
        }
    }

    Console.WriteLine($"\nNotes: {workOrder.Notes}");
    Console.WriteLine("\n✓ Work order successfully created and saved to Cosmos DB");
}
catch (InvalidOperationException ex)
{
    Console.Error.WriteLine($"Configuration Error: {ex.Message}");
    Environment.Exit(1);
}
catch (Exception ex)
{
    Console.Error.WriteLine($"Error: {ex.Message}");
    if (ex.InnerException != null)
        Console.Error.WriteLine($"  Inner: {ex.InnerException.Message}");
    Environment.Exit(1);
}
finally
{
    await serviceProvider.GetRequiredService<CosmosDbService>().DisposeAsync();
    await serviceProvider.GetRequiredService<RepairPlannerAgent>().DisposeAsync();
}
