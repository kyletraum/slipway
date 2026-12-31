using System.Diagnostics;
using Aspire.Hosting.Testing;
using Microsoft.Extensions.Hosting;
using Slipway.AppHost;
using YamlDotNet.RepresentationModel;
using Slipway.Naming;

namespace Slipway.E2E;

/// <summary>
/// The compose file this repository's AppHost publishes, written in process to a temporary folder: no
/// Aspire CLI, no Docker, and never the developer's aspire-output/.
/// </summary>
public sealed class PublishedComposeFile : IAsyncLifetime
{
    public string Directory { get; } = System.IO.Directory.CreateTempSubdirectory("slipway-compose-").FullName;
    public string ComposePath => Path.Combine(Directory, "docker-compose.yaml");
    public string Text { get; private set; } = null!;
    public YamlMappingNode Root { get; private set; } = null!;

    public async ValueTask InitializeAsync()
    {
        await PublishAsync(Directory);
        Text = await File.ReadAllTextAsync(ComposePath);
        var yaml = new YamlStream();
        yaml.Load(new StringReader(Text));
        Root = (YamlMappingNode)yaml.Documents[0].RootNode;
    }

    public static async Task PublishAsync(string directory)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromMinutes(2));
        var builder = await DistributedApplicationTestingBuilder.CreateAsync<Projects.AppHost>(
            ["--operation", "publish", "--step", "publish", "--output-path", directory], timeout.Token);
        // Set, so nothing generated here can be written to the developer's user secrets (AppFixture).
        foreach (var parameter in new[] { "postgres-password", "api-db-password", "setup-code" })
            builder.Configuration[$"Parameters:{parameter}"] = Guid.NewGuid().ToString("N");
        await using var app = await builder.BuildAsync(timeout.Token);
        await app.RunAsync(timeout.Token);
    }

    public ValueTask DisposeAsync()
    {
        System.IO.Directory.Delete(Directory, recursive: true);
        return ValueTask.CompletedTask;
    }
}

/// <summary>
/// The two services as published (first test), and as Compose
/// runs them, once (second). Both run in CI. The second starts postgres and the two commands
/// alone, so it needs neither the Migrator's image nor the Api's.
/// </summary>
public class BackupServicesTests(PublishedComposeFile published) : IClassFixture<PublishedComposeFile>
{
    static CancellationToken Ct => TestContext.Current.CancellationToken;

    static readonly string[] Commands = ["backup", "restore"];

    static YamlMappingNode Map(YamlNode node, string key) => (YamlMappingNode)node[key];
    static List<string> Items(YamlNode node, string key) => [.. ((YamlSequenceNode)node[key]).Select(n => n.ToString())];
    static List<string> Keys(YamlMappingNode node) => [.. node.Children.Keys.Select(k => k.ToString())];

    [Fact]
    public void The_two_commands_are_published_as_the_scripts_need_them()
    {
        var services = Map(published.Root, "services");
        var configs = Map(published.Root, "configs");
        var postgresImage = services["postgres"]["image"].ToString();
        Assert.EndsWith($"@sha256:{PostgresImage.Sha256}", postgresImage);

        foreach (var name in Commands)
        {
            var service = Map(services, name);
            Assert.EndsWith($"{PostgresImage.Repository}@sha256:{PostgresImage.Sha256}", service["image"].ToString());
            Assert.Equal(["bash", $"/ops/{name}.sh"], Items(service, "entrypoint"));
            Assert.Equal(["ops"], Items(service, "profiles"));
            Assert.Contains("/work:size=64m,mode=0700", Items(service, "tmpfs"));
            Assert.Equal(["postgres"], Keys(Map(service, "depends_on")));
            Assert.Equal("service_healthy", service["depends_on"]["postgres"]["condition"].ToString());
            foreach (var absent in new[] { "restart", "command", "ports" })
                Assert.DoesNotContain(absent, Keys(service));

            // The key ring and nothing else: no host path is declared.
            var mount = Assert.Single((YamlSequenceNode)service["volumes"]);
            Assert.Equal("volume", mount["type"].ToString());
            Assert.Equal(BackupSettings.KeysVolume, mount["source"].ToString());
            Assert.Equal(BackupSettings.FilesRoot, mount["target"].ToString());
            Assert.Equal(name == "backup" ? "true" : "false", mount["read_only"].ToString());

            var environment = Map(service, "environment").Children.ToDictionary(e => e.Key.ToString(), e => e.Value.ToString());
            var expected = new Dictionary<string, string>(BackupSettings.Environment)
            {
                ["PGHOST"] = "postgres", ["PGPORT"] = "5432", ["PGUSER"] = "postgres", ["PGPASSWORD"] = "${POSTGRES_PASSWORD}",
            };
            Assert.Equal(expected.OrderBy(e => e.Key, StringComparer.Ordinal), environment.OrderBy(e => e.Key, StringComparer.Ordinal));

            // The scripts, whole: configs from a file beside the compose file, the committed bytes.
            var files = ((YamlSequenceNode)service["configs"]).ToDictionary(c => c["target"].ToString(), c => c["source"].ToString());
            Assert.Equal(BackupSettings.Scripts.Select(s => $"/ops/{s}").Order(), files.Keys.Order());
            foreach (var (target, source) in files)
            {
                var config = Map(configs, source);
                Assert.Equal(["file"], Keys(config));
                Assert.Equal(
                    File.ReadAllText(Path.Combine(RepositoryRoot(), "deploy", "backup", Path.GetFileName(target))),
                    File.ReadAllText(Path.Combine(published.Directory, config["file"].ToString())));
            }
        }
        Assert.DoesNotContain("BINDMOUNT", published.Text);
    }

    /// <summary>
    /// What each service may still do, and where it may write. A service that is not listed fails, so a new one
    /// is not forgotten.
    /// </summary>
    static readonly Dictionary<string, (string[] Capabilities, string[] Writable)> Allowed = new()
    {
        ["api"] = ([], ["/tmp"]),
        ["migrator"] = ([], ["/tmp"]),
        // Its image starts as root, hands the data directory to its own user, and becomes that user.
        ["postgres"] = (["CHOWN", "DAC_OVERRIDE", "SETGID", "SETUID"], ["/tmp", "/var/run/postgresql"]),
        // They run as root, to use the operator's files and to give the app its own.
        ["backup"] = (["CHOWN", "DAC_OVERRIDE"], ["/tmp", "/work"]),
        ["restore"] = (["CHOWN", "DAC_OVERRIDE", "FOWNER"], ["/tmp", "/work"]),
    };

    [Fact]
    public void Every_service_is_read_only_and_can_gain_no_privileges()
    {
        var services = Map(published.Root, "services");
        Assert.Equal(Allowed.Keys.Order(), Keys(services).Order());
        foreach (var (name, (capabilities, writable)) in Allowed)
        {
            var service = Map(services, name);
            string[] Settings(string key) => Keys(service).Contains(key) ? [.. Items(service, key).Order()] : [];
            Assert.True(Keys(service).Contains("read_only") && service["read_only"].ToString() == "true", $"{name} can write to its image");
            Assert.Equal(["ALL"], Settings("cap_drop"));
            Assert.Equal(capabilities, Settings("cap_add"));
            Assert.Equal(["no-new-privileges:true"], Settings("security_opt"));
            Assert.Equal(writable, Settings("tmpfs").Select(t => t.Split(':')[0]));
            Assert.DoesNotContain("privileged", Keys(service));
            Assert.DoesNotContain("docker.sock", service.ToString());
        }
    }

    /// <summary>
    /// Every deploy but the first publishes over the last one's files, and the publisher copies the
    /// scripts without overwriting, so a second `aspire deploy` failed. The scripts must also be the new ones, and a neighbor's file kept.
    /// </summary>
    [Fact]
    public async Task A_second_publish_into_the_same_folder_replaces_the_scripts()
    {
        var folder = Directory.CreateTempSubdirectory("slipway-republish-");
        try
        {
            foreach (var name in Commands)
            {
                Directory.CreateDirectory(Path.Combine(folder.FullName, name));
                foreach (var script in BackupSettings.Scripts)
                    await File.WriteAllTextAsync(Path.Combine(folder.FullName, name, script), "an earlier deploy's", Ct);
                await File.WriteAllTextAsync(Path.Combine(folder.FullName, name, "not-ours.txt"), "kept", Ct);
            }

            await PublishedComposeFile.PublishAsync(folder.FullName);

            foreach (var name in Commands)
            {
                foreach (var script in BackupSettings.Scripts)
                    Assert.Equal(
                        await File.ReadAllTextAsync(Path.Combine(RepositoryRoot(), "deploy", "backup", script), Ct),
                        await File.ReadAllTextAsync(Path.Combine(folder.FullName, name, script), Ct));
                Assert.Equal("kept", await File.ReadAllTextAsync(Path.Combine(folder.FullName, name, "not-ours.txt"), Ct));
            }
        }
        finally
        {
            folder.Delete(recursive: true);
        }
    }

    static string RepositoryRoot()
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (!File.Exists(Path.Combine(directory!.FullName, "Slipway.slnx")))
            directory = directory.Parent;
        return directory.FullName;
    }

    /// <summary>
    /// One backup and one restore under Compose, on the published file, over a small seed the
    /// scripts can read. Then a second backup of what was restored, whose manifest must be the first's.
    /// The restored stack has a new superuser password, as a new machine's .env would.
    /// </summary>
    [Fact]
    public async Task Compose_runs_a_backup_and_a_restore_of_it()
    {
        // A fixed name would escape the project's scope, and mount the developer's own volume.
        Assert.DoesNotContain("name", Keys(published.Root));
        foreach (var (name, volume) in Map(published.Root, "volumes").Children)
            Assert.DoesNotContain("name", Keys((YamlMappingNode)volume));

        var stack = new Stack(published.ComposePath);
        try
        {
            // `up` with no service named would start these; neither command is among them.
            Assert.Equal(["api", "migrator", "postgres"], Lines(await stack.OkAsync("config", "--services")).Order());

            await stack.OkAsync("up", "-d", "--wait", "postgres");
            await stack.OkAsync("exec", "-T", "-e", $"PGPASSWORD={stack.Superuser}", "postgres", "psql", "-U", "postgres", "-qc", $"CREATE DATABASE {AppNames.Database.Name}");
            await stack.OkAsync("exec", "-T", "-e", $"PGPASSWORD={stack.Superuser}", "postgres", "psql", "-U", "postgres", "-d", AppNames.Database.Name, "-qc", """
                CREATE TABLE "__EFMigrationsHistory" (migration_id text PRIMARY KEY);
                INSERT INTO "__EFMigrationsHistory" VALUES ('20260101000000_Seed');
                CREATE TABLE identity_user (id text PRIMARY KEY);
                INSERT INTO identity_user VALUES ('u1');
                """);
            await stack.OkAsync("run", "--rm", "-T", "--entrypoint", "bash", "restore", "-c",
                "mkdir /files/keys && echo '<key/>' > /files/keys/key-1.xml && echo half > /files/keys/key-2.xml.tmp");

            var file = await BackupAsync(stack);
            var manifest = await ManifestAsync(stack, file);
            Assert.Contains("table public.identity_user 1 ", manifest);
            Assert.Contains("file key-1.xml", Lines(manifest));
            Assert.DoesNotContain("key-2", manifest);

            await stack.OkAsync("down", "-v");
            stack.NewSuperuser();
            var restored = await stack.OkAsync(["run", "--rm", "-T", .. stack.HostPaths, "restore", file]);
            Assert.Contains("restore: step 8 rename", restored);

            // What the first command started, with no Migrator among it.
            Assert.Equal(["postgres"], Lines(await stack.OkAsync("ps", "-a", "--services")));
            Assert.Equal(["750 1654:1654 /files", "755 1654:1654 /files/keys", "600 1654:1654 /files/keys/key-1.xml"],
                Lines(await stack.OkAsync("run", "--rm", "-T", "--entrypoint", "bash", "backup", "-c", "stat -c '%a %u:%g %n' /files /files/keys /files/keys/*")));
            Assert.Equal(WithoutTime(manifest), WithoutTime(await ManifestAsync(stack, await BackupAsync(stack))));
        }
        finally
        {
            await stack.DisposeAsync();
        }
    }

    static async Task<string> BackupAsync(Stack stack)
    {
        var output = await stack.OkAsync(["run", "--rm", "-T", .. stack.Owner, .. stack.HostPaths, "backup"]);
        var file = Lines(output).Single(l => l.StartsWith("backup: wrote ", StringComparison.Ordinal))["backup: wrote ".Length..];
        // From the host, as the operator: on Linux this opens only if BACKUP_OWNER was honored.
        await using var opened = File.OpenRead(Path.Combine(stack.Backups, file));
        return file;
    }

    static Task<string> ManifestAsync(Stack stack, string file) => stack.OkAsync(["run", "--rm", "-T", .. stack.HostPaths, "--entrypoint", "bash", "backup", "-c",
        $"set -euo pipefail; export GNUPGHOME=/work; gpg --batch --quiet --pinentry-mode loopback --passphrase-file /run/passphrase --decrypt /backups/{file} | tar -xO manifest"]);

    static string[] Lines(string text) => text.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
    static List<string> WithoutTime(string manifest) => [.. Lines(manifest).Where(l => !l.StartsWith("time ", StringComparison.Ordinal))];

    /// <summary>The published stack under this test's own project name, which scopes its volumes, removed with them.</summary>
    sealed class Stack : IAsyncDisposable
    {
        readonly string project = $"{AppNames.Groups.Test}-{Guid.NewGuid().ToString("N")[..8]}";
        readonly string compose;
        readonly DirectoryInfo host = Directory.CreateTempSubdirectory("slipway-compose-host-");

        public string Superuser { get; private set; } = Guid.NewGuid().ToString("N");
        public string Backups => Path.Combine(host.FullName, "backups");
        public string[] HostPaths => ["-v", $"{Backups}:/backups", "-v", $"{Path.Combine(host.FullName, "passphrase")}:/run/passphrase:ro"];
        public string[] Owner { get; }

        public Stack(string compose)
        {
            this.compose = compose;
            Directory.CreateDirectory(Backups);
            File.WriteAllText(Path.Combine(host.FullName, "passphrase"), "six invented words for this test\n");
            Owner = OperatingSystem.IsWindows() ? [] : ["-e", $"BACKUP_OWNER={Id("-u")}:{Id("-g")}"];
        }

        public void NewSuperuser() => Superuser = Guid.NewGuid().ToString("N");

        static string Id(string which)
        {
            using var process = Process.Start(new ProcessStartInfo("id", [which]) { RedirectStandardOutput = true })!;
            return process.StandardOutput.ReadToEnd().Trim();
        }

        /// <summary>A compose command that must succeed. Returns its standard output.</summary>
        public async Task<string> OkAsync(params string[] args)
        {
            var (exit, stdout, stderr) = await RunAsync(args, Ct);
            Assert.True(exit == 0, $"docker compose {string.Join(' ', args)}: exit {exit}{Environment.NewLine}{stdout}{stderr}");
            return stdout;
        }

        async Task<(int, string, string)> RunAsync(string[] args, CancellationToken ct)
        {
            var start = new ProcessStartInfo("docker", ["compose", "-p", project, "-f", compose, .. args])
            {
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                RedirectStandardInput = true,
            };
            // The file's variables. The images and ports of services this never starts are placeholders.
            foreach (var (key, value) in new Dictionary<string, string>
            {
                ["POSTGRES_PASSWORD"] = Superuser, ["API_DB_PASSWORD"] = "unused",
                ["SETUP_CODE"] = "unused", ["API_IMAGE"] = "unused", ["MIGRATOR_IMAGE"] = "unused", ["API_PORT"] = "8080",
            })
                start.Environment[key] = value;
            using var process = Process.Start(start)!;
            process.StandardInput.Close();
            var (stdout, stderr) = (process.StandardOutput.ReadToEndAsync(ct), process.StandardError.ReadToEndAsync(ct));
            await process.WaitForExitAsync(ct);
            return (process.ExitCode, await stdout, await stderr);
        }

        /// <summary>On failure too, and when the test is canceled.</summary>
        public async ValueTask DisposeAsync()
        {
            await RunAsync(["--profile", "ops", "down", "-v", "--remove-orphans"], CancellationToken.None);
            host.Delete(recursive: true);
        }
    }

    /// <summary>
    /// The deployed instance is named so, in its volumes, its cookies and on its sign-in page, apart from the run
    /// instance's, and answers on this app's own port, on loopback only.
    /// </summary>
    [Fact]
    public void The_published_stack_is_named_the_deployed_instance()
    {
        var services = Map(published.Root, "services");
        Assert.Equal("DEV (deployed)", services["api"]["environment"]["App__EnvironmentLabel"].ToString());
        Assert.Equal(AppNames.Instances.Deployed, services["api"]["environment"]["App__Instance"].ToString());
        var volumes = Keys(Map(published.Root, "volumes"));
        Assert.Contains(AppNames.Volumes.DeployedDatabase, volumes);
        Assert.Contains(AppNames.Volumes.DeployedKeys, volumes);
        Assert.DoesNotContain(volumes, v => v.Contains("run", StringComparison.Ordinal));
        Assert.StartsWith($"127.0.0.1:{AppNames.PublishedPort}:", Assert.Single(Items(services["api"], "ports")));
    }
}
