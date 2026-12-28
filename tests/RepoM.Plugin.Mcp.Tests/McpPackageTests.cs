namespace RepoM.Plugin.Mcp.Tests;

using System;
using System.Threading.Tasks;
using AwesomeAssertions;
using FakeItEasy;
using Microsoft.Extensions.Logging;
using RepoM.Core.Plugin;
using RepoM.Core.Repositories.Store;
using RepoM.Plugin.Mcp.PersistentConfiguration;
using SimpleInjector;
using Xunit;

public class McpPackageTests
{
    [Fact]
    public void Name_ShouldReturn_McpPackage()
    {
        // arrange
        var sut = new McpPackage();

        // act & assert
        sut.Name.Should().Be("McpPackage");
    }

    [Fact]
    public void RegisterServices_ShouldBeSuccessful_WhenExternalDependenciesAreRegistered()
    {
        // arrange
        var container = new Container();
        RegisterExternals(container);
        var sut = new McpPackage();

        // act
        sut.RegisterServices(container);

        // assert
        Action verify = () => container.Verify(VerificationOption.VerifyAndDiagnose);
        verify.Should().NotThrow();
    }

    [Fact]
    public void RegisterServices_ShouldFail_WhenExternalDependenciesAreNotRegistered()
    {
        // arrange
        var container = new Container();
        var sut = new McpPackage();

        // act
        sut.RegisterServices(container);

        // assert
        Action verify = () => container.Verify(VerificationOption.VerifyAndDiagnose);
        verify.Should().Throw<InvalidOperationException>();
    }

    [Theory]
    [InlineData(null)]
    [InlineData("test-api-key")]
    public async Task RegisterServices_ShouldPreserveOptionalApiKey(string? apiKey)
    {
        var container = new Container();
        RegisterExternals(container);
        var packageConfiguration = A.Fake<IPackageConfiguration>();
        A.CallTo(() => packageConfiguration.GetConfigurationVersionAsync()).Returns(1);
        A.CallTo(() => packageConfiguration.LoadConfigurationAsync<McpConfigV1>())
            .Returns(new McpConfigV1 { Port = 17823, ApiKey = apiKey });

        await new McpPackage().RegisterServicesAsync(container, packageConfiguration);

        container.GetInstance<IMcpConfiguration>().ApiKey.Should().Be(apiKey);
    }

    [Theory]
    [InlineData(null, null, true, true)]
    [InlineData(false, true, false, true)]
    [InlineData(true, false, true, false)]
    public async Task RegisterServices_ShouldApplyEndpointConfiguration(
        bool? enableMcp,
        bool? enableHttpApi,
        bool expectedMcp,
        bool expectedHttpApi)
    {
        var container = new Container();
        RegisterExternals(container);
        var packageConfiguration = A.Fake<IPackageConfiguration>();
        A.CallTo(() => packageConfiguration.GetConfigurationVersionAsync()).Returns(1);
        A.CallTo(() => packageConfiguration.LoadConfigurationAsync<McpConfigV1>())
            .Returns(new McpConfigV1 { EnableMcp = enableMcp, EnableHttpApi = enableHttpApi });

        await new McpPackage().RegisterServicesAsync(container, packageConfiguration);

        var configuration = container.GetInstance<IMcpConfiguration>();
        configuration.EnableMcp.Should().Be(expectedMcp);
        configuration.EnableHttpApi.Should().Be(expectedHttpApi);
    }

    [Fact]
    public async Task RegisterServices_ShouldDefaultToNoApiKey()
    {
        var container = new Container();
        RegisterExternals(container);
        var packageConfiguration = A.Fake<IPackageConfiguration>();

        await new McpPackage().RegisterServicesAsync(container, packageConfiguration);

        container.GetInstance<IMcpConfiguration>().ApiKey.Should().BeNull();
        A.CallTo(() => packageConfiguration.PersistConfigurationAsync(
            A<McpConfigV1>.That.Matches(config => config.ApiKey == null), 1)).MustHaveHappenedOnceExactly();
    }

    [Fact]
    public async Task RegisterServices_ShouldPersistDefaults_WhenCurrentConfigurationIsMissing()
    {
        var container = new Container();
        RegisterExternals(container);
        var packageConfiguration = A.Fake<IPackageConfiguration>();
        A.CallTo(() => packageConfiguration.GetConfigurationVersionAsync()).Returns(1);
        A.CallTo(() => packageConfiguration.LoadConfigurationAsync<McpConfigV1>()).Returns((McpConfigV1?)null);

        await new McpPackage().RegisterServicesAsync(container, packageConfiguration);

        container.GetInstance<IMcpConfiguration>().Port.Should().Be(17823);
        A.CallTo(() => packageConfiguration.PersistConfigurationAsync(
            A<McpConfigV1>.That.Matches(config => config.Port == 17823 && config.ApiKey == null), 1))
            .MustHaveHappenedOnceExactly();
    }

    [Theory]
    [InlineData(null, 17823)]
    [InlineData(0, 17823)]
    [InlineData(65536, 17823)]
    [InlineData(1, 1)]
    [InlineData(65535, 65535)]
    public async Task RegisterServices_ShouldUseDefaultForMissingOrInvalidPort(int? port, int expectedPort)
    {
        var container = new Container();
        RegisterExternals(container);
        var packageConfiguration = A.Fake<IPackageConfiguration>();
        A.CallTo(() => packageConfiguration.GetConfigurationVersionAsync()).Returns(1);
        A.CallTo(() => packageConfiguration.LoadConfigurationAsync<McpConfigV1>())
            .Returns(new McpConfigV1 { Port = port });

        await new McpPackage().RegisterServicesAsync(container, packageConfiguration);

        container.GetInstance<IMcpConfiguration>().Port.Should().Be(expectedPort);
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    public async Task RegisterServices_ShouldRejectBlankApiKey(string apiKey)
    {
        var container = new Container();
        var packageConfiguration = A.Fake<IPackageConfiguration>();
        A.CallTo(() => packageConfiguration.GetConfigurationVersionAsync()).Returns(1);
        A.CallTo(() => packageConfiguration.LoadConfigurationAsync<McpConfigV1>())
            .Returns(new McpConfigV1 { ApiKey = apiKey });
        Func<Task> register = () => new McpPackage().RegisterServicesAsync(container, packageConfiguration);

        await register.Should().ThrowAsync<InvalidOperationException>().WithMessage("*API key cannot be empty*");
    }

    private static void RegisterExternals(Container container)
    {
        container.RegisterSingleton(A.Fake<IRepositoryStore>);
        container.RegisterSingleton(A.Fake<ILogger>);
    }
}

file static class PackageExtensions
{
    public static void RegisterServices(this IPackage self, Container container)
    {
        var packageConfiguration = A.Fake<IPackageConfiguration>();
        self.RegisterServicesAsync(container, packageConfiguration).GetAwaiter().GetResult();
    }
}
