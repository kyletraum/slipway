using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Npgsql;
using Slipway.Domain;
using Slipway.Infrastructure;

namespace Slipway.Integration;

/// <summary>
/// What the database itself holds for authentication and audit: the schema's own guarantees,
/// whatever the endpoints do.
/// </summary>
public class AuthSchemaTests(PostgresFixture pg) : IClassFixture<PostgresFixture>
{
    [Fact]
    public async Task The_migrated_database_has_Identitys_passkey_table()
    {
        // The design-time factory and the Migrator have no Identity services; without the schema
        // supplied to them they model Identity Version1, which has no passkey table.
        var tables = await pg.ScalarAsync<string[]>("""
            SELECT array_agg(table_name::text ORDER BY table_name) FROM information_schema.tables
             WHERE table_schema = 'public' AND table_name LIKE 'identity_user%'
            """);

        Assert.Equal(["identity_user", "identity_user_claim", "identity_user_login", "identity_user_passkey", "identity_user_token"], tables ?? []);
    }

    [Fact]
    public async Task A_passkey_round_trips_through_its_json_column()
    {
        // Against real Postgres, with the snake_case convention, every field: EF's in-memory provider
        // cannot read the JSON-mapped data back at all.
        var user = new SlipwayUser { UserName = "passkey-owner", Role = UserRole.Admin };
        // Whole seconds: the JSON column keeps microseconds, as a timestamp does, and drops the last
        // tick of a DateTimeOffset (32.2323065 comes back 32.2323060). Harmless for a
        // passkey's creation time; the test compares every field exactly.
        var created = DateTimeOffset.FromUnixTimeSeconds(DateTimeOffset.UtcNow.AddDays(-1).ToUnixTimeSeconds());
        var data = new IdentityPasskeyData
        {
            PublicKey = [1, 2, 3, 4],
            Name = "Laptop",
            CreatedAt = created,
            SignCount = 7,
            Transports = ["internal", "hybrid"],
            IsUserVerified = true,
            IsBackupEligible = true,
            IsBackedUp = false,
            AttestationObject = [5, 6],
            ClientDataJson = [7, 8, 9],
        };
        await using (var db = pg.CreateSuperuserContext())
        {
            db.Users.Add(user);
            db.UserPasskeys.Add(new IdentityUserPasskey<string> { CredentialId = [42, 43], UserId = user.Id, Data = data });
            await db.SaveChangesAsync(TestContext.Current.CancellationToken);
        }

        await using var read = pg.CreateSuperuserContext();
        var passkey = await read.UserPasskeys.SingleAsync(p => p.UserId == user.Id, TestContext.Current.CancellationToken);

        Assert.Equal([42, 43], passkey.CredentialId);
        Assert.Equivalent(data, passkey.Data, strict: true);
    }

    /// <summary>Forgetting the role is an error, by either route, and never a quiet default.</summary>
    [Fact]
    public async Task A_user_without_a_role_is_refused()
    {
        await using var db = pg.CreateSuperuserContext();
        db.Users.Add(new SlipwayUser { UserName = "forgotten" });
        await Assert.ThrowsAnyAsync<Exception>(() => db.SaveChangesAsync(TestContext.Current.CancellationToken));
        Assert.Equal(0L, await pg.ScalarAsync<long>("SELECT count(*) FROM identity_user WHERE user_name = 'forgotten'"));

        var error = await Assert.ThrowsAsync<PostgresException>(() => pg.ExecuteAsync("""
            INSERT INTO identity_user (id, user_name, email_confirmed, phone_number_confirmed, two_factor_enabled, lockout_enabled, access_failed_count)
                VALUES ('f', 'forgotten', false, false, false, false, 0)
            """));
        Assert.Equal(PostgresErrorCodes.NotNullViolation, error.SqlState);
    }

    [Theory]
    [InlineData("UPDATE audit_event SET actor = 'rewritten'")]
    [InlineData("DELETE FROM audit_event")]
    [InlineData("TRUNCATE audit_event")]
    public async Task An_audit_event_cannot_be_changed_or_removed(string sql)
    {
        await pg.ExecuteAsync("INSERT INTO audit_event (kind, actor, environment) VALUES ('sign_in_failed', 'unknown', 'Test')");

        var error = await Assert.ThrowsAsync<PostgresException>(() => pg.ExecuteAsync(sql));

        Assert.Equal(PostgresErrorCodes.RestrictViolation, error.SqlState);
        Assert.Contains("audit_event is append-only", error.MessageText);
    }

    [Theory]
    [InlineData("UPDATE used_setup_code SET used_at = now()")]
    [InlineData("DELETE FROM used_setup_code")]
    [InlineData("TRUNCATE used_setup_code")]
    public async Task A_spent_setup_code_cannot_be_changed_or_removed(string sql)
    {
        // What makes a code single-use across reset-owner: clearing the user leaves this table alone.
        await pg.ExecuteAsync($"INSERT INTO used_setup_code (sha256) VALUES ('{SetupCode.Sha256Hex(Guid.NewGuid().ToString())}')");

        var error = await Assert.ThrowsAsync<PostgresException>(() => pg.ExecuteAsync(sql));

        Assert.Equal(PostgresErrorCodes.RestrictViolation, error.SqlState);
        Assert.Contains("used_setup_code is append-only", error.MessageText);
    }

    [Fact]
    public async Task A_setup_code_is_recorded_as_spent_once()
    {
        var hash = SetupCode.Sha256Hex("the same code");
        await using (var db = pg.CreateSuperuserContext())
        {
            db.UsedSetupCodes.Add(new UsedSetupCode { Sha256 = hash });
            await db.SaveChangesAsync(TestContext.Current.CancellationToken);
        }

        await using var again = pg.CreateSuperuserContext();
        again.UsedSetupCodes.Add(new UsedSetupCode { Sha256 = SetupCode.Sha256Hex("THE-SAME code") }); // normalizes to the same
        var error = await Assert.ThrowsAsync<DbUpdateException>(() => again.SaveChangesAsync(TestContext.Current.CancellationToken));

        Assert.Equal(PostgresErrorCodes.UniqueViolation, Assert.IsType<PostgresException>(error.InnerException).SqlState);
    }

    [Fact]
    public async Task An_audit_event_round_trips_with_its_kind()
    {
        // The enum's labels are multi-word: the declared labels and MapEnum's translator must agree.
        await using (var db = pg.CreateSuperuserContext())
        {
            db.AuditEvents.Add(new AuditEvent { Kind = AuditEventKind.SessionsRevoked, Actor = "owner", Environment = "Test", ConnectionAddress = "::1" });
            await db.SaveChangesAsync(TestContext.Current.CancellationToken);
        }

        await using var read = pg.CreateSuperuserContext();
        var row = await read.AuditEvents.SingleAsync(e => e.Kind == AuditEventKind.SessionsRevoked, TestContext.Current.CancellationToken);

        Assert.Equal(("owner", "::1"), (row.Actor, row.ConnectionAddress));
        Assert.Equal("sessions_revoked", await pg.ScalarAsync<string>("SELECT kind::text FROM audit_event WHERE kind = 'sessions_revoked'"));
        Assert.True(row.OccurredAt > DateTimeOffset.UtcNow.AddMinutes(-5), "occurred_at defaults to now()");
    }
}
