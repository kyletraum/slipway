// The app model. Postgres -> Migrator (one-shot) -> Api -> web.
// The Migrator exits, and the Api waits for it to exit 0.
// The browser calls a relative /api; Vite proxies it under `aspire run`,
// and at publish the built web app is served by the Api from wwwroot.
using Aspire.Hosting.Docker.Resources.ComposeNodes;
using Aspire.Hosting.Docker.Resources.ServiceNodes;
using Aspire.Hosting.Docker.Resources.ServiceNodes.Swarm;
using Aspire.Hosting.Pipelines;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Slipway.AppHost;
using Slipway.Naming;

QuietBackchannel.Install();

var builder = DistributedApplication.CreateBuilder(args);

// Publish target is Docker Compose. No dashboard in the published stack: it would be
// emitted with no host IP (every interface) and restart: always, listed in no document.
// Its name becomes part of the Compose project's, aspire-<name>-<code>, which is what Docker Desktop shows.
builder.AddDockerComposeEnvironment(AppNames.Slug)
    .WithDashboard(false);

// Pinned by digest, the same constant the tests' containers use.
var postgres = builder.AddPostgres("postgres")
    .WithImage(PostgresImage.Repository, PostgresImage.Tag)
    .WithImageSHA256(PostgresImage.Sha256);

// The named volume is OPT-IN in run mode. DistributedApplicationTestingBuilder randomizes ports and
// nothing else, so an unconditional WithDataVolume would mount the developer's real data into every
// test run. The launch profiles, which `aspire run` always applies, set Postgres:KeepData; the test
// builder leaves it unset, and tests/E2E asserts that.
// PUBLISH always gets one: a deployed database must outlive its container.
// A demo run never gets one: like a hosted demo it starts afresh, and visitors must not meet real data.
var demo = builder.ExecutionContext.IsRunMode && builder.Configuration.GetValue("Demo", false);
var volume = builder.ExecutionContext.IsPublishMode ? AppNames.Volumes.DeployedDatabase
    : !demo && builder.Configuration.GetValue("Postgres:KeepData", false) ? AppNames.Volumes.RunDatabase
    : null;
if (volume is not null)
    postgres.WithDataVolume(volume);

// Aspire gives a container a random name, with nothing in it to say which app it belongs to. So it gets the app's
// name, and the label by which Docker Desktop puts containers under one heading. A deployed copy has both from Compose.
// Only the launch profiles set KeepData. Tests start several at once, so theirs keep the random name.
NameAndGroup(postgres);

postgres.PublishAsDockerComposeService((_, service) =>
{
    // The publisher writes no healthcheck, and degrades every WaitFor to service_started
    // (its service_healthy branch is commented out). Without this the Migrator can connect
    // before Postgres accepts connections.
    service.Healthcheck = new()
    {
        Test = ["CMD-SHELL", "pg_isready -U postgres"],
        Interval = "5s",
        Timeout = "3s",
        Retries = 10,
        StartPeriod = "10s",
    };
    service.Restart = "unless-stopped";
    service.Deploy = MemoryLimit("256M");
    // The image starts as root, hands the data directory to its own user, and becomes that user. The second
    // directory holds its local socket.
    Restrict(service, writable: ["/tmp:size=64m", "/var/run/postgresql:size=1m"], "CHOWN", "DAC_OVERRIDE", "SETGID", "SETUID");
});

var db = postgres.AddDatabase("app", databaseName: AppNames.Database.Name);

// The password of the API's own login, which the Migrator sets on every run.
// persist: true, unlike the setup code: without it a fresh value is generated on every
// `aspire run` while the volume keeps the old one. `aspire deploy` keeps it in its
// deployment state, as it does postgres-password. No specials: DatabaseLogins refuses
// anything but ASCII letters and digits, for which SASLprep changes nothing.
var apiLogin = builder.AddParameter("api-db-password",
    new GenerateParameterDefault { MinLength = 22, Special = false }, secret: true, persist: true);

var migrator = builder.AddDotnetProject("migrator", "../Migrator/Migrator.csproj")
    .WithReference(db)
    .WithEnvironment("DatabaseLogins__ApiPassword", apiLogin)
    .WaitFor(db)
    .PublishAsDockerComposeService((_, service) =>
    {
        // Overwrite the service_started entry the publisher wrote. No restart policy: this is
        // a one-shot, and the Api waits for it to EXIT (service_completed_successfully).
        service.DependsOn["postgres"] = new() { Condition = "service_healthy" };
        Restrict(service, writable: ["/tmp:size=64m"]);
    });

// `SampleData=seed aspire run` fills an empty run copy with sample events, and `reset` replaces what is
// there. Run mode only: a deployed copy is production, where the Migrator refuses both.
// The environment is passed on because the Migrator has no launch profile to name it, and without a name
// it counts as production.
if (builder.ExecutionContext.IsRunMode)
{
    migrator.WithEnvironment("DOTNET_ENVIRONMENT", demo ? "Demo" : builder.Environment.EnvironmentName);
    if (builder.Configuration["SampleData"] is { Length: > 0 } sampleData)
        migrator.WithEnvironment("SampleData", sampleData);
}

// The first-run setup code, a secret parameter the AppHost generates.
// 29 characters from Aspire's lower-case alphabet, which already leaves out i, l and o: about
// 131 bits, and nothing to misread.
// Not persisted: under `aspire run` a fresh code is generated on every start, and `aspire deploy`
// writes the resolved value to .env.<environment>. The Api accepts it only while no user exists,
// and refuses any code already spent (used_setup_code), so a stale value cannot enroll anyone.
var setupCode = builder.AddParameter("setup-code",
    new GenerateParameterDefault { MinLength = 29, Lower = true, Upper = false, Numeric = false, Special = false },
    secret: true);

// The Api connects as its own login, which owns nothing. Not
// WithReference(db): that hands the Api the superuser's password, in the connection string and
// as separate variables. Built the way Aspire builds the server's own string
// (PostgresServerResource.ConnectionString), over the same endpoint; it survives publish
// as the compose service's host and port, with the password as ${API_DB_PASSWORD}. The Migrator
// has made the login and set its password by the time the Api starts (WaitForCompletion below).
var apiConnection = ReferenceExpression.Create(
    $"Host={postgres.Resource.PrimaryEndpoint.Property(EndpointProperty.Host)};Port={postgres.Resource.PrimaryEndpoint.Property(EndpointProperty.Port)};Database={db.Resource.DatabaseName};Username={AppNames.Database.ApiLogin};Password={apiLogin}");

var api = builder.AddDotnetProject("api", "../Api/Api.csproj")
    .WithEnvironment("ConnectionStrings__app", apiConnection)
    .WithEnvironment("Enrollment__SetupCode", setupCode)
    // Its cookies carry the copy's name, or signing in to one copy would sign the person out of the other.
    .WithEnvironment("App__Instance", builder.ExecutionContext.IsPublishMode ? AppNames.Instances.Deployed : AppNames.Instances.Run)
    // The sign-in page names the instance, so a passkey picker's `localhost` is never the only clue.
    .WithEnvironment("App__EnvironmentLabel", builder.ExecutionContext.IsPublishMode ? "DEV (deployed)" : demo ? "DEMO (run)" : "DEV (run)")
    // Aspire's publish default trusts X-Forwarded-For and -Proto from any
    // client, so every caller would choose its own address and scheme. There is no proxy to trust.
    .DisableForwardedHeaders()
    .WaitForCompletion(migrator)
    // /health is mapped in development only.
    .WithHttpHealthCheck(demo ? "/api/v1/system/health" : "/health")
    .WithExternalHttpEndpoints()
    .PublishAsDockerComposeService((_, service) =>
    {
        // The Api on LOOPBACK. The publisher writes a bare "${API_PORT}" (no host IP,
        // so Docker binds every interface), and a compose override cannot remove it - `ports`
        // appends. Kestrel still binds 0.0.0.0 inside the container (ASPNETCORE_HTTP_PORTS);
        // loopback is purely a property of this publish string.
        service.Ports = service.Ports.Select(p => $"127.0.0.1:{AppNames.PublishedPort}:{p}").ToList();
        service.Restart = "unless-stopped";
        service.Deploy = MemoryLimit("512M");
        Restrict(service, writable: ["/tmp:size=64m"]);
    });

// Under `aspire run` every email goes to a local mailbox, with a page to read it on, and nothing leaves the machine.
// The Api does not wait for it: without a mailbox the app still runs, and says that an email was not sent.
if (builder.ExecutionContext.IsRunMode)
{
    var mailbox = builder.AddContainer("mailbox", MailboxImage.Repository, MailboxImage.Tag)
        .WithImageSHA256(MailboxImage.Sha256)
        .WithEnvironment("MP_DISABLE_VERSION_CHECK", "true")
        // It will hold sign-in links, and no web page the developer visits may read them under a name of its own.
        .WithEnvironment("MP_ALLOWED_HOSTS", "localhost")
        .WithEndpoint(targetPort: MailboxImage.SmtpPort, name: "smtp")
        .WithHttpEndpoint(targetPort: MailboxImage.PagePort, name: "http");
    NameAndGroup(mailbox);
    var smtp = mailbox.GetEndpoint("smtp");
    api.WithEnvironment("Email__Host", smtp.Property(EndpointProperty.Host))
        .WithEnvironment("Email__Port", smtp.Property(EndpointProperty.Port))
        .WithEnvironment("Email__Security", "None")
        .WithEnvironment("Email__From", $"{AppNames.Slug}@example.com");
}
else
{
    // A deployed copy sends email only when its owner names a mail server, in the AppHost's user secrets. They are
    // read here by hand, and only this section of them: Aspire leaves them out of a Production deploy, and the
    // passwords beside them belong to the run copy.
    var email = new ConfigurationBuilder().AddUserSecrets<Program>(optional: true)
        .AddConfiguration(builder.Configuration).Build().GetSection("Email");
    if (email["Host"] is { Length: > 0 })
    {
        foreach (var key in new[] { "Host", "Port", "Security", "From", "ReplyTo" })
            if (email[key] is { Length: > 0 } value)
                api.WithEnvironment($"Email__{key}", value);
        if (email["UserName"] is { Length: > 0 } user)
            api.WithEnvironment("Email__UserName", builder.AddParameter("email-username", ComposeValue.Escape(user)))
                .WithEnvironment("Email__Password", builder.AddParameter("email-password", ComposeValue.Escape(email["Password"] ?? ""), secret: true));
    }
}

// `Demo=true aspire run`: the app as a visitor meets it, on a throwaway database with sample events.
if (demo)
    api.WithEnvironment("ASPNETCORE_ENVIRONMENT", "Demo").WithEnvironment("DOTNET_ENVIRONMENT", "Demo")
        .WithEnvironment("Demo__TellAddress", "owner@example.com"); // the local mailbox takes it

var web = builder.AddViteApp("web", "../../web")
    .WithReference(api)
    .WaitFor(api);

api.PublishWithContainerFiles(web, "wwwroot");

// The data-protection key ring, the root of trust for every cookie and
// token, outlives the container. Declared as a mount annotation, so the compose file declares the
// volume too (a volume added only in the compose callback is never declared). Mounted AT
// /home/app, which the image's `app` user (UID 1654) owns: Docker initializes an empty named
// volume from the mount point's own ownership, where a fresh path would be root's and unwritable.
// Under `aspire run` the Api is a process, and keeps its keys in the user profile.
if (builder.ExecutionContext.IsPublishMode)
{
    api.WithAnnotation(new ContainerMountAnnotation(BackupSettings.KeysVolume, "/home/app", ContainerMountType.Volume, isReadOnly: false));
    api.WithEnvironment("DataProtection__KeyPath", $"/home/app/{BackupSettings.KeysDirectory}");
}

// The origins the Api's passkey check accepts. Under `aspire run` the page
// is the Vite dev server's, on a port Aspire allocates; published, the Api serves the page itself,
// on the port the compose file publishes on loopback.
string publishedOrigin = $"http://localhost:{AppNames.PublishedPort}";
if (builder.ExecutionContext.IsPublishMode)
    api.WithEnvironment("Auth__AllowedOrigins", publishedOrigin);
else
    api.WithEnvironment("Auth__AllowedOrigins", web.GetEndpoint("http"));

// The backup and the restore, one-shot services of the published stack, run
// by `docker compose run --rm`. A backup reads the key ring; a restore writes it.
if (builder.ExecutionContext.IsPublishMode)
{
    AddBackupCommand("backup", keysReadOnly: true);
    AddBackupCommand("restore", keysReadOnly: false);

    // The publisher copies a SourcePath file without overwriting, so the second `aspire deploy` into
    // aspire-output/ failed on the first one's copies. Remove
    // those, by name, just before it writes them again.
#pragma warning disable ASPIREPIPELINES001, ASPIREPIPELINES004 // the pipeline's API is marked experimental
    builder.Pipeline.AddStep("remove-published-backup-scripts", context =>
    {
        var output = context.Services.GetRequiredService<IPipelineOutputService>().GetOutputDirectory();
        foreach (var command in new[] { "backup", "restore" })
            foreach (var script in BackupSettings.Scripts)
                if (Path.Combine(output, command, script) is var copy && File.Exists(copy))
                    File.Delete(copy);
        return Task.CompletedTask;
    }, requiredBy: $"publish-{AppNames.Slug}");
#pragma warning restore ASPIREPIPELINES001, ASPIREPIPELINES004
}

builder.Build().Run();

void NameAndGroup<T>(IResourceBuilder<T> container) where T : ContainerResource
{
    if (!builder.ExecutionContext.IsRunMode)
        return;
    var byHand = builder.Configuration.GetValue("Postgres:KeepData", false);
    var group = !byHand ? AppNames.Groups.Test : demo ? AppNames.Groups.Demo : AppNames.Groups.Run;
    container.WithContainerRuntimeArgs("--label", $"com.docker.compose.project={group}");
    if (byHand)
        container.WithContainerName($"{group}-{container.Resource.Name}");
}

// The two host paths, /backups and /run/passphrase, are NOT declared here: a declared bind mount
// publishes as an empty variable, and Compose then mounts aspire-output/, beside .env. They
// are given with -v when the command runs, and the scripts refuse without them.
void AddBackupCommand(string name, bool keysReadOnly)
{
    var command = builder.AddContainer(name, PostgresImage.Repository, PostgresImage.Tag)
        .WithImageSHA256(PostgresImage.Sha256)
        .WithEnvironment("PGHOST", postgres.Resource.PrimaryEndpoint.Property(EndpointProperty.Host))
        .WithEnvironment("PGPORT", postgres.Resource.PrimaryEndpoint.Property(EndpointProperty.Port))
        .WithEnvironment("PGUSER", "postgres")
        // The superuser's, as the Migrator holds it: a restore creates a database.
        .WithEnvironment("PGPASSWORD", postgres.Resource.PasswordParameter)
        .WithVolume(BackupSettings.KeysVolume, BackupSettings.FilesRoot, keysReadOnly)
        // SourcePath is the one form that publishes the scripts whole: a source directory publishes an
        // empty bind mount, and inline Contents have every $VAR replaced by Compose.
        .WithContainerFiles(BackupSettings.ScriptsDirectory, BackupSettings.Scripts.Select(file => new ContainerFile
        {
            Name = file,
            SourcePath = Path.GetFullPath(Path.Combine(builder.AppHostDirectory, "../../deploy/backup", file)),
        }))
        .WaitFor(postgres)
        .PublishAsDockerComposeService((_, service) =>
        {
            // A profile, so neither `up` nor `aspire deploy` ever starts it.
            service.Profiles = ["ops"];
            // The script is in the entrypoint, so `run --rm restore <file>` appends its argument. bash
            // by name: Compose ignores a config's mode, and the image's own entrypoint starts a second
            // server when its first argument begins with "-".
            service.Entrypoint = ["bash", $"{BackupSettings.ScriptsDirectory}/{name}.sh"];
            // Root, without most of root's powers: it reads the app's private files and writes to the operator's
            // directory. FOWNER is the restore's, which sets the mode of files it has already given to the app.
            Restrict(service, writable: ["/tmp:size=16m", $"{BackupSettings.WorkDirectory}:size={BackupSettings.WorkSize},mode=0700"],
                name == "restore" ? ["CHOWN", "DAC_OVERRIDE", "FOWNER"] : ["CHOWN", "DAC_OVERRIDE"]);
            service.DependsOn["postgres"] = new() { Condition = "service_healthy" };
        });
    foreach (var (key, value) in BackupSettings.Environment)
        command.WithEnvironment(key, value);
}

// Without limits, one runaway request takes the host down with it. These leave a small app room to
// spare; measure (cgroup memory.peak) before giving it heavier work. .NET grows its heap into whatever
// is free, and under a limit caps it at 75% of that.
static Deploy MemoryLimit(string memory) => new() { Resources = new() { Limits = new() { Memory = memory } } };

// Someone who breaks into a container finds nothing to change that outlives it but the service's own volumes,
// and no way to more privileges. Each service names the few it needs. What is writable is kept in memory.
static void Restrict(Service service, string[] writable, params string[] capabilities)
{
    service.ReadOnly = true;
    service.Tmpfs = [.. writable];
    service.CapDrop = ["ALL"];
    if (capabilities.Length > 0)
        service.CapAdd = [.. capabilities];
    service.SecurityOpt = ["no-new-privileges:true"];
}
