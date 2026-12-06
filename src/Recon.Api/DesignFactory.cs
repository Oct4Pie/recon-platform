using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Design;
using Recon.Core;

namespace Recon.Api;

public sealed class DesignFactory : IDesignTimeDbContextFactory<ReconDb>
{
    public ReconDb CreateDbContext(string[] args) =>
        new(new DbContextOptionsBuilder<ReconDb>()
            .UseSqlServer("Server=localhost;Database=Recon;Integrated Security=true;TrustServerCertificate=true")
            .Options);
}
