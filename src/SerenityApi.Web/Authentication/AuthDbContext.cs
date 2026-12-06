using Microsoft.EntityFrameworkCore;
using OpenIddict.EntityFrameworkCore.Models;

namespace SerenityApi.Authentication;

public sealed class AuthDbContext(DbContextOptions<AuthDbContext> options) : DbContext(options)
{
    internal const string Schema = "auth";
    internal DbSet<ManagedClientState> ManagedClients => Set<ManagedClientState>();
    internal DbSet<TokenFamily> TokenFamilies => Set<TokenFamily>();
    internal DbSet<BrowserLoginSession> BrowserLoginSessions => Set<BrowserLoginSession>();

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        base.OnModelCreating(modelBuilder);
        modelBuilder.HasDefaultSchema(Schema);
        modelBuilder.Entity<BrowserLoginSession>().ToTable("BrowserLoginSessions");
        modelBuilder.Entity<OpenIddictEntityFrameworkCoreAuthorization>()
            .ToTable("OpenIddictAuthorizations", table => table.UseSqlOutputClause(false));
        modelBuilder.Entity<OpenIddictEntityFrameworkCoreToken>()
            .ToTable("OpenIddictTokens", table => table.UseSqlOutputClause(false));
        var client = modelBuilder.Entity<ManagedClientState>();
        client.ToTable("ManagedClients", table => table.UseSqlOutputClause(false));
        client.HasKey(item => item.ClientId);
        client.Property(item => item.ClientId).HasMaxLength(100);
        client.Property(item => item.ApplicationId).HasMaxLength(100);
        client.Property(item => item.Fingerprint).HasMaxLength(64).IsFixedLength();
        var family = modelBuilder.Entity<TokenFamily>();
        family.ToTable("TokenFamilies", table => table.UseSqlOutputClause(false));
        family.Property(item => item.Subject).HasMaxLength(50);
        family.Property(item => item.ClientId).HasMaxLength(100);
        family.Property(item => item.AuthorizationId).HasMaxLength(100);
        family.Property(item => item.TenantBinding).HasMaxLength(128).UseCollation("Latin1_General_100_BIN2");
        family.HasIndex(item => new { item.Subject, item.TenantId, item.SecurityRevision });
        family.HasIndex(item => new { item.BrowserLoginId, item.ClientId });
        family.HasIndex(item => new { item.ClientId, item.RevokedAt });
        family.HasIndex(item => new { item.Subject, item.SecurityRevision });
        family.HasIndex(item => new { item.CleanupAttempts, item.RevokedAt, item.Id })
            .HasFilter("[RevokedAt] IS NOT NULL AND [CleanupCompletedAt] IS NULL");
    }
}
