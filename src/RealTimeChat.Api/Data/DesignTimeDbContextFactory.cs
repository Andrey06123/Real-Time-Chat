using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Design;

namespace RealTimeChat.Api.Data;

/// <summary>Used only by the <c>dotnet ef</c> tooling to create migrations.</summary>
public class DesignTimeDbContextFactory : IDesignTimeDbContextFactory<ChatDbContext>
{
    public ChatDbContext CreateDbContext(string[] args)
    {
        var options = new DbContextOptionsBuilder<ChatDbContext>()
            .UseNpgsql("Host=localhost;Database=realtimechat;Username=postgres;Password=postgres")
            .Options;
        return new ChatDbContext(options);
    }
}
