using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Identity.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.Extensions.DependencyInjection;
using Npgsql.EntityFrameworkCore.PostgreSQL.Infrastructure;
using Npgsql.NameTranslation;
using Slipway.Domain;

namespace Slipway.Infrastructure;

/// <summary>
/// The one context, and Identity's user store (<see cref="IdentityUserContext{TUser}"/>: users,
/// claims, logins, tokens and passkeys; the role is a column of <c>SlipwayUser</c>). This file is the platform's half; the
/// app's tables are in App/AppModel.cs.
/// </summary>
public partial class SlipwayDbContext(DbContextOptions<SlipwayDbContext> options) : IdentityUserContext<SlipwayUser>(options)
{
    public DbSet<AuditEvent> AuditEvents => Set<AuditEvent>();
    public DbSet<UsedSetupCode> UsedSetupCodes => Set<UsedSetupCode>();
    public DbSet<PersonAddress> PersonAddresses => Set<PersonAddress>();
    public DbSet<Invitation> Invitations => Set<Invitation>();

    /// <summary>
    /// Identity's schema version, which carries the passkey table. Identity reads it ONLY from
    /// <c>IdentityOptions</c> in the context's application services: overriding the virtual
    /// <c>SchemaVersion</c> property leaves the model without passkeys. So every host registers it
    /// (<see cref="AddIdentitySchema"/>), and a context built with no application services gets
    /// <see cref="Standalone"/>.
    /// </summary>
    public static readonly Version IdentitySchema = IdentitySchemaVersions.Version3;

    public static IServiceCollection AddIdentitySchema(IServiceCollection services) =>
        services.Configure<IdentityOptions>(o => o.Stores.SchemaVersion = IdentitySchema);

    static readonly IServiceProvider Standalone = AddIdentitySchema(new ServiceCollection()).BuildServiceProvider();

    /// <summary>
    /// For a context built outside a host (the design-time factory, test fixtures): supplies the
    /// Identity schema as application services. Under AddDbContext the host's own services are
    /// already attached, before any options action runs, and are left alone.
    /// </summary>
    public static DbContextOptionsBuilder WithIdentitySchema(DbContextOptionsBuilder options) =>
        options.Options.FindExtension<CoreOptionsExtension>()?.ApplicationServiceProvider is null
            ? options.UseApplicationServiceProvider(Standalone)
            : options;

    /// <summary>
    /// The one place the provider is configured. The runtime composition roots and the
    /// design-time factory both call it, so migrations are generated against the same
    /// mapping the application runs with.
    /// </summary>
    public static void Configure(DbContextOptionsBuilder options, string? connectionString) =>
        WithIdentitySchema(options)
            .UseNpgsql(connectionString, Npgsql)
            .UseSnakeCaseNamingConvention();

    public static void Npgsql(NpgsqlDbContextOptionsBuilder npgsql) =>
        npgsql.MapEnum<AuditEventKind>("audit_event_kind").MapEnum<UserRole>("user_role");

    protected override void OnModelCreating(ModelBuilder model)
    {
        // Identity's tables, renamed to the platform's convention: the naming convention renames
        // columns and keys, but not a table name Identity sets explicitly ("AspNetUsers").
        base.OnModelCreating(model);
        model.Entity<SlipwayUser>(e =>
        {
            e.ToTable("identity_user");
            e.HasIndex(u => u.NormalizedUserName).HasDatabaseName("identity_user_name_unique");
            e.HasIndex(u => u.NormalizedEmail).HasDatabaseName("identity_user_email");
        });
        model.Entity<IdentityUserClaim<string>>().ToTable("identity_user_claim");
        model.Entity<IdentityUserLogin<string>>().ToTable("identity_user_login");
        model.Entity<IdentityUserToken<string>>().ToTable("identity_user_token");
        model.Entity<IdentityUserPasskey<string>>().ToTable("identity_user_passkey");

        // Declared, so the labels keep the enum's order: MapEnum alone emits them alphabetically.
        // snake_case, as MapEnum's default translator is (sign_in_succeeded).
        model.HasPostgresEnum("audit_event_kind", Labels<AuditEventKind>());
        model.HasPostgresEnum("user_role", Labels<UserRole>());

        model.ApplyConfigurationsFromAssembly(typeof(SlipwayDbContext).Assembly);

        static string[] Labels<TEnum>() where TEnum : struct, Enum =>
            Enum.GetNames<TEnum>().Select(new NpgsqlSnakeCaseNameTranslator().TranslateMemberName).ToArray();
    }
}
