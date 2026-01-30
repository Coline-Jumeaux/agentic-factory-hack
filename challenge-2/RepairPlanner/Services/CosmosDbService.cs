using Microsoft.Azure.Cosmos;
using Microsoft.Azure.Cosmos.Linq;
using Microsoft.Extensions.Logging;
using RepairPlanner.Models;

namespace RepairPlanner.Services;

/// <summary>
/// Service for interacting with Azure Cosmos DB.
/// Handles querying technicians, parts inventory, and creating work orders.
/// </summary>
public sealed class CosmosDbService : IAsyncDisposable
{
    private readonly CosmosClient _cosmosClient;
    private readonly CosmosDbOptions _options;
    private readonly ILogger<CosmosDbService> _logger;
    private Database? _database;
    private Container? _techniciansContainer;
    private Container? _partsContainer;
    private Container? _workOrdersContainer;

    public CosmosDbService(CosmosDbOptions options, ILogger<CosmosDbService> logger)
    {
        _options = options ?? throw new ArgumentNullException(nameof(options));
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));

        if (string.IsNullOrWhiteSpace(options.Endpoint))
            throw new ArgumentException("Cosmos DB endpoint is required", nameof(options));

        if (string.IsNullOrWhiteSpace(options.Key))
            throw new ArgumentException("Cosmos DB key is required", nameof(options));

        if (string.IsNullOrWhiteSpace(options.DatabaseName))
            throw new ArgumentException("Database name is required", nameof(options));

        _cosmosClient = new CosmosClient(options.Endpoint, options.Key);
    }

    /// <summary>
    /// Initializes Cosmos DB containers on first use.
    /// </summary>
    public async Task InitializeAsync(CancellationToken cancellationToken = default)
    {
        try
        {
            _database = _cosmosClient.GetDatabase(_options.DatabaseName);
            _techniciansContainer = _database.GetContainer(_options.TechniciansContainer);
            _partsContainer = _database.GetContainer(_options.PartsContainer);
            _workOrdersContainer = _database.GetContainer(_options.WorkOrdersContainer);

            _logger.LogInformation("Cosmos DB initialized successfully");
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Failed to initialize Cosmos DB containers");
            throw;
        }
    }

    /// <summary>
    /// Queries available technicians who have at least one of the required skills.
    /// </summary>
    public async Task<List<Technician>> GetTechniciansBySkillsAsync(
        IReadOnlyList<string> requiredSkills,
        CancellationToken cancellationToken = default)
    {
        if (_techniciansContainer == null)
        {
            throw new InvalidOperationException("Service not initialized. Call InitializeAsync first.");
        }

        if (requiredSkills == null || requiredSkills.Count == 0)
        {
            _logger.LogWarning("No skills provided to query technicians");
            return new List<Technician>();
        }

        try
        {
            var technicians = new List<Technician>();

            // Query for technicians who are available and have required skills
            var query = _techniciansContainer.GetItemLinqQueryable<Technician>()
                .Where(t => t.Availability == "available")
                .ToFeedIterator();

            while (query.HasMoreResults)
            {
                var response = await query.ReadNextAsync(cancellationToken);
                technicians.AddRange(response);
            }

            // Filter to those with at least one required skill and sort by experience/match
            var matched = technicians
                .Where(t => t.Skills.Any(skill =>
                    requiredSkills.Any(req => 
                        req.Equals(skill, StringComparison.OrdinalIgnoreCase))))
                .OrderByDescending(t => t.YearsOfExperience)
                .ThenBy(t => t.CurrentAssignments)
                .ToList();

            _logger.LogInformation(
                "Found {TechnicianCount} technicians matching skills: {Skills}",
                matched.Count,
                string.Join(", ", requiredSkills));

            return matched;
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error querying technicians by skills");
            throw;
        }
    }

    /// <summary>
    /// Fetches parts by their part numbers.
    /// </summary>
    public async Task<List<Part>> GetPartsByNumbersAsync(
        IReadOnlyList<string> partNumbers,
        CancellationToken cancellationToken = default)
    {
        if (_partsContainer == null)
        {
            throw new InvalidOperationException("Service not initialized. Call InitializeAsync first.");
        }

        if (partNumbers == null || partNumbers.Count == 0)
        {
            _logger.LogWarning("No part numbers provided");
            return new List<Part>();
        }

        try
        {
            var parts = new List<Part>();

            // Query for parts matching the provided part numbers
            var query = _partsContainer.GetItemLinqQueryable<Part>()
                .Where(p => partNumbers.Contains(p.PartNumber))
                .ToFeedIterator();

            while (query.HasMoreResults)
            {
                var response = await query.ReadNextAsync(cancellationToken);
                parts.AddRange(response);
            }

            _logger.LogInformation(
                "Retrieved {PartCount} parts from {RequestedCount} part numbers",
                parts.Count,
                partNumbers.Count);

            return parts;
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error querying parts by numbers");
            throw;
        }
    }

    /// <summary>
    /// Creates a new work order in Cosmos DB.
    /// </summary>
    public async Task<WorkOrder> CreateWorkOrderAsync(
        WorkOrder workOrder,
        CancellationToken cancellationToken = default)
    {
        if (_workOrdersContainer == null)
        {
            throw new InvalidOperationException("Service not initialized. Call InitializeAsync first.");
        }

        if (workOrder == null)
            throw new ArgumentNullException(nameof(workOrder));

        try
        {
            // Generate ID and work order number if not set
            workOrder.Id ??= Guid.NewGuid().ToString();
            workOrder.WorkOrderNumber ??= $"WO-{DateTime.UtcNow:yyyyMMdd}-{Guid.NewGuid().ToString()[..8].ToUpper()}";
            workOrder.CreatedAt = DateTime.UtcNow;

            // Partition key should be the status
            var response = await _workOrdersContainer.CreateItemAsync(
                workOrder,
                new PartitionKey(workOrder.Status),
                cancellationToken: cancellationToken);

            _logger.LogInformation(
                "Created work order {WorkOrderNumber} for machine {MachineId}",
                workOrder.WorkOrderNumber,
                workOrder.MachineId);

            return response.Resource;
        }
        catch (CosmosException ex) when (ex.StatusCode == System.Net.HttpStatusCode.Conflict)
        {
            _logger.LogWarning(ex, "Work order {Id} already exists", workOrder.Id);
            throw;
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error creating work order {Id}", workOrder.Id);
            throw;
        }
    }

    /// <summary>
    /// Updates an existing work order.
    /// </summary>
    public async Task<WorkOrder> UpdateWorkOrderAsync(
        WorkOrder workOrder,
        CancellationToken cancellationToken = default)
    {
        if (_workOrdersContainer == null)
        {
            throw new InvalidOperationException("Service not initialized. Call InitializeAsync first.");
        }

        if (workOrder == null)
            throw new ArgumentNullException(nameof(workOrder));

        try
        {
            var response = await _workOrdersContainer.UpsertItemAsync(
                workOrder,
                new PartitionKey(workOrder.Status),
                cancellationToken: cancellationToken);

            _logger.LogInformation(
                "Updated work order {WorkOrderNumber}",
                workOrder.WorkOrderNumber);

            return response.Resource;
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error updating work order {Id}", workOrder.Id);
            throw;
        }
    }

    /// <summary>
    /// Gets a technician by ID.
    /// </summary>
    public async Task<Technician?> GetTechnicianByIdAsync(
        string technicianId,
        CancellationToken cancellationToken = default)
    {
        if (_techniciansContainer == null)
        {
            throw new InvalidOperationException("Service not initialized. Call InitializeAsync first.");
        }

        if (string.IsNullOrWhiteSpace(technicianId))
        {
            return null;
        }

        try
        {
            var response = await _techniciansContainer.ReadItemAsync<Technician>(
                technicianId,
                new PartitionKey(technicianId),
                cancellationToken: cancellationToken);

            return response.Resource;
        }
        catch (CosmosException ex) when (ex.StatusCode == System.Net.HttpStatusCode.NotFound)
        {
            _logger.LogWarning("Technician {TechnicianId} not found", technicianId);
            return null;
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error retrieving technician {TechnicianId}", technicianId);
            throw;
        }
    }

    /// <summary>
    /// Gets a part by ID.
    /// </summary>
    public async Task<Part?> GetPartByIdAsync(
        string partId,
        CancellationToken cancellationToken = default)
    {
        if (_partsContainer == null)
        {
            throw new InvalidOperationException("Service not initialized. Call InitializeAsync first.");
        }

        if (string.IsNullOrWhiteSpace(partId))
        {
            return null;
        }

        try
        {
            var response = await _partsContainer.ReadItemAsync<Part>(
                partId,
                new PartitionKey(partId),
                cancellationToken: cancellationToken);

            return response.Resource;
        }
        catch (CosmosException ex) when (ex.StatusCode == System.Net.HttpStatusCode.NotFound)
        {
            _logger.LogWarning("Part {PartId} not found", partId);
            return null;
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error retrieving part {PartId}", partId);
            throw;
        }
    }

    /// <summary>
    /// Disposes the Cosmos DB client.
    /// </summary>
    public async ValueTask DisposeAsync()
    {
        if (_cosmosClient != null)
        {
            _cosmosClient.Dispose();
            _logger.LogInformation("Cosmos DB client disposed");
        }
        await ValueTask.CompletedTask;
    }
}
