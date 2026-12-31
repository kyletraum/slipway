using Aspire.Hosting;
using Aspire.Hosting.ApplicationModel;
using Aspire.Hosting.Testing;
using Slipway.Naming;

namespace Slipway.E2E;

/// <summary>
/// No test process ever mounts a named volume. Asserted on the app model the test
/// builder produces, before anything starts - so a regression fails here, not by quietly
/// writing test data into the developer's database.
/// </summary>
public class AppModelTests
{
    [Fact]
    public async Task The_test_builder_mounts_no_volume()
    {
        var builder = await DistributedApplicationTestingBuilder.CreateAsync<Projects.AppHost>(TestContext.Current.CancellationToken);

        var mounts = builder.Resources
            .SelectMany(r => r.Annotations.OfType<ContainerMountAnnotation>().Select(m => (r.Name, m)))
            .Where(x => x.m.Type == ContainerMountType.Volume)
            .Select(x => $"{x.Name}: {x.m.Source} -> {x.m.Target}")
            .ToList();

        Assert.Empty(mounts);
    }

    /// <summary>What the launch profiles set: the data is kept, in this app's own run volume.</summary>
    [Fact]
    public async Task Keeping_the_data_mounts_this_apps_run_volume()
    {
        var builder = await DistributedApplicationTestingBuilder.CreateAsync<Projects.AppHost>(
            ["--Postgres:KeepData=true"], TestContext.Current.CancellationToken);

        var mount = Assert.Single(builder.Resources.Single(r => r.Name == "postgres").Annotations.OfType<ContainerMountAnnotation>());
        Assert.Equal(AppNames.Volumes.RunDatabase, mount.Source);
    }

    /// <summary>Docker Desktop shows each kind of run under its own heading, and none of them as another app's.</summary>
    [Theory]
    [InlineData(AppNames.Groups.Run, "--Postgres:KeepData=true")]
    [InlineData(AppNames.Groups.Demo, "--Postgres:KeepData=true", "--Demo=true")]
    [InlineData(AppNames.Groups.Test)]
    [InlineData(AppNames.Groups.Test, "--Demo=true")]
    public async Task The_database_container_is_named_and_grouped_after_this_app(string group, params string[] settings)
    {
        var builder = await DistributedApplicationTestingBuilder.CreateAsync<Projects.AppHost>(settings, TestContext.Current.CancellationToken);
        var context = new ContainerRuntimeArgsCallbackContext([], TestContext.Current.CancellationToken);
        var postgres = builder.Resources.Single(r => r.Name == "postgres");
        foreach (var annotation in postgres.Annotations.OfType<ContainerRuntimeArgsCallbackAnnotation>())
            await annotation.Callback(context);

        Assert.Equal(["--label", $"com.docker.compose.project={group}"], context.Args);
        // Tests start several at once, and two containers cannot share a name.
        Assert.Equal(group == AppNames.Groups.Test ? null : $"{group}-postgres",
            postgres.Annotations.OfType<ContainerNameAnnotation>().LastOrDefault()?.Name);
    }

    /// <summary>Anybody may change a demo's data, so a demo run must not open the developer's own.</summary>
    [Fact]
    public async Task A_demo_run_never_mounts_the_run_volume()
    {
        var builder = await DistributedApplicationTestingBuilder.CreateAsync<Projects.AppHost>(
            ["--Postgres:KeepData=true", "--Demo=true"], TestContext.Current.CancellationToken);

        Assert.DoesNotContain(builder.Resources.SelectMany(r => r.Annotations.OfType<ContainerMountAnnotation>()), m => m.Type == ContainerMountType.Volume);
    }

    /// <summary>
    /// The setup code is generated as 29 characters from the alphabet that leaves
    /// out i, l and o (about 131 bits), and it reaches the Api as configuration. Checked on the app
    /// model without starting it: resolving the parameter's VALUE waits for the app to start
    /// (a first version of this test hung), so the test draws from the parameter's own
    /// generator and checks that the Api's environment names the parameter.
    /// </summary>
    [Fact]
    public async Task The_setup_code_is_generated_long_and_unambiguous()
    {
        var builder = await DistributedApplicationTestingBuilder.CreateAsync<Projects.AppHost>(TestContext.Current.CancellationToken);
        var parameter = builder.Resources.OfType<ParameterResource>().Single(p => p.Name == "setup-code");

        Assert.True(parameter.Secret);
        var generator = Assert.IsType<GenerateParameterDefault>(parameter.Default);
        Assert.Matches("^[a-hjkmnp-z]{29}$", generator.GetDefaultValue());

        var api = builder.Resources.Single(r => r.Name == "api");
        var context = new EnvironmentCallbackContext(new DistributedApplicationExecutionContext(DistributedApplicationOperation.Run));
        foreach (var callback in api.Annotations.OfType<EnvironmentCallbackAnnotation>())
            await callback.Callback(context);
        Assert.Same(parameter, context.EnvironmentVariables["Enrollment__SetupCode"]);
    }

    /// <summary>
    /// The app model runs the image the drill tests, pinned by
    /// digest, with the authentication the drill's servers copy. Seen failing with WithImageSHA256
    /// removed from the AppHost, and with the shared InitDbArgs edited.
    /// </summary>
    [Fact]
    public async Task Postgres_runs_the_pinned_image_with_the_drills_authentication()
    {
        var builder = await DistributedApplicationTestingBuilder.CreateAsync<Projects.AppHost>(TestContext.Current.CancellationToken);
        var postgres = builder.Resources.OfType<PostgresServerResource>().Single();

        var image = postgres.Annotations.OfType<ContainerImageAnnotation>().Single();
        Assert.Equal(Slipway.AppHost.PostgresImage.Repository, image.Image);
        Assert.Null(image.Tag); // WithImageSHA256 replaces the tag: the digest is what runs, the tag is for the reader
        Assert.Equal(Slipway.AppHost.PostgresImage.Sha256, image.SHA256);

        var context = new EnvironmentCallbackContext(new DistributedApplicationExecutionContext(DistributedApplicationOperation.Publish));
        foreach (var callback in postgres.Annotations.OfType<EnvironmentCallbackAnnotation>())
            await callback.Callback(context);
        Assert.Equal(Slipway.AppHost.PostgresImage.HostAuthMethod, context.EnvironmentVariables["POSTGRES_HOST_AUTH_METHOD"]);
        Assert.Equal(Slipway.AppHost.PostgresImage.InitDbArgs, context.EnvironmentVariables["POSTGRES_INITDB_ARGS"]);
    }

    /// <summary>
    /// The Api's connection uses its own login's parameter, and NO
    /// value in its environment reaches the postgres password, which WithReference(db) would hand
    /// it as the connection string and as separate variables. Read from the app model, so it runs
    /// in CI. Seen failing with WithReference(db) put back.
    /// </summary>
    [Fact]
    public async Task The_Api_connects_with_its_own_password_and_never_the_superusers()
    {
        var builder = await DistributedApplicationTestingBuilder.CreateAsync<Projects.AppHost>(TestContext.Current.CancellationToken);
        var postgres = builder.Resources.OfType<PostgresServerResource>().Single();
        var apiLogin = builder.Resources.OfType<ParameterResource>().Single(p => p.Name == "api-db-password");

        var api = builder.Resources.Single(r => r.Name == "api");
        var context = new EnvironmentCallbackContext(new DistributedApplicationExecutionContext(DistributedApplicationOperation.Publish));
        foreach (var callback in api.Annotations.OfType<EnvironmentCallbackAnnotation>())
            await callback.Callback(context);

        var connection = Assert.IsType<ReferenceExpression>(context.EnvironmentVariables["ConnectionStrings__app"]);
        Assert.Contains(apiLogin, Providers(connection));
        Assert.Contains($"Username={AppNames.Database.ApiLogin}", connection.Format);
        var reaching = context.EnvironmentVariables.Where(v => Providers(v.Value).Contains(postgres.PasswordParameter)).Select(v => v.Key).ToList();
        Assert.True(reaching.Count == 0, "the postgres password reaches the Api through: " + string.Join(", ", reaching));
    }

    /// <summary>Every value provider a value is built from, followed through nested expressions and connection strings.</summary>
    static IEnumerable<object> Providers(object? value) => value switch
    {
        ReferenceExpression e => e.ValueProviders.SelectMany(p => Providers(p).Prepend(p)),
        IResourceWithConnectionString r => Providers(r.ConnectionStringExpression).Prepend(r),
        ConnectionStringReference c => Providers(c.Resource),
        _ => [],
    };

    /// <summary>
    /// Both instances are DEV, and the sign-in page and the cookies say which. Under `aspire run`
    /// the label is "DEV (run)"; the published one is checked in BackupServicesTests.
    /// </summary>
    [Fact]
    public async Task The_api_is_labeled_as_the_run_instance()
    {
        var builder = await DistributedApplicationTestingBuilder.CreateAsync<Projects.AppHost>(TestContext.Current.CancellationToken);
        var api = builder.Resources.Single(r => r.Name == "api");
        var context = new EnvironmentCallbackContext(new DistributedApplicationExecutionContext(DistributedApplicationOperation.Run));
        foreach (var callback in api.Annotations.OfType<EnvironmentCallbackAnnotation>())
            await callback.Callback(context);
        Assert.Equal("DEV (run)", context.EnvironmentVariables["App__EnvironmentLabel"]);
        Assert.Equal(AppNames.Instances.Run, context.EnvironmentVariables["App__Instance"]);
    }
}
