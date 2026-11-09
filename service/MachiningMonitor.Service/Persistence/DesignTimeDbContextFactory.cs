// Module: DesignTimeDbContextFactory.cs
// Creates the SQL model for EF migration tooling without starting the HTTP host or opening a database connection.

using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Design;

namespace MachiningMonitor.Service.Persistence;

/// <summary>Creates the SQL model for migration tooling without starting the API or connecting to a database.</summary>
public sealed class DesignTimeDbContextFactory : IDesignTimeDbContextFactory<MonitorDbContext>
{

    /// <summary>Builds a SQL Server context for migration generation; creating it does not open the placeholder connection.</summary>
    public MonitorDbContext CreateDbContext(string[] args) => new(new DbContextOptionsBuilder<MonitorDbContext>()
        .UseSqlServer("Server=localhost;Database=MachiningMonitor;Integrated Security=True;Encrypt=True").Options);
}
