namespace RepoM.Plugin.AzureDevOps.Tests;

using System;
using System.Threading.Tasks;
using FakeItEasy;
using Microsoft.Extensions.Logging;
using Newtonsoft.Json;
using RepoM.Api.Common;
using RepoM.Core.Plugin;
using RepoM.Plugin.AzureDevOps.Internal;
using RepoM.Plugin.AzureDevOps.PersistentConfiguration;
using SimpleInjector;
using Xunit;
using AwesomeAssertions;

public class AzureDevOpsPackageTests
{
    private readonly Container _container;
    private readonly IPackageConfiguration _packageConfiguration;
    private readonly IAppSettingsService _appSettingsService;

    public AzureDevOpsPackageTests()
    {
        _packageConfiguration = A.Fake<IPackageConfiguration>();
        _appSettingsService = A.Fake<IAppSettingsService>();
        _container = new Container();

        var azureDevopsConfigV1 = new AzureDevopsConfigV1
            {
                PersonalAccessToken = "PAT",
                BaseUrl = "https://dev.azure.com/MyOrg",
            };
        A.CallTo(() => _packageConfiguration.GetConfigurationVersionAsync()).Returns(Task.FromResult(1 as int?));
        A.CallTo(() => _packageConfiguration.LoadConfigurationAsync<AzureDevopsConfigV1>()).ReturnsLazily(() => azureDevopsConfigV1);
    }

    [Fact]
    public async Task RegisterServices_ShouldBeSuccessful_WhenExternalDependenciesAreRegistered()
    {
        // arrange
        RegisterExternals(_container);
        var sut = new AzureDevOpsPackage();

        // act
        await sut.RegisterServicesAsync(_container, _packageConfiguration);

        // assert
        A.CallTo(() => _packageConfiguration.PersistConfigurationAsync(A<AzureDevopsConfigV2>.That.Matches(c =>
            c.PersonalAccessToken == "PAT" && c.BaseUrl == "https://dev.azure.com/MyOrg" &&
            c.IntervalUpdatePullRequests == TimeSpan.FromMinutes(4) && c.IntervalUpdateProjects == TimeSpan.FromMinutes(10) && !c.RefreshOnShow), 2))
            .MustHaveHappenedOnceExactly();
        // implicit, Verify throws when container is not valid.
        _container.Verify(VerificationOption.VerifyAndDiagnose);
    }

    [Theory]
    [InlineData(null)]
    [InlineData(3)]
    [InlineData(10)]
    public async Task RegisterServices_ShouldPersistNewConfig_WhenVersionIsNotCorrect(int? version)
    {
        // arrange
        A.CallTo(() => _packageConfiguration.GetConfigurationVersionAsync()).Returns(Task.FromResult(version));
        RegisterExternals(_container);
        var sut = new AzureDevOpsPackage();

        // act
        await sut.RegisterServicesAsync(_container, _packageConfiguration);

        // assert
        A.CallTo(() => _packageConfiguration.PersistConfigurationAsync(A<AzureDevopsConfigV2>._, 2)).MustHaveHappenedOnceExactly();

        // implicit, Verify throws when container is not valid.
        _container.Verify(VerificationOption.VerifyAndDiagnose);
    }
    
    [Fact]
    public async Task RegisterServices_ShouldFail_WhenExternalDependenciesAreNotRegistered()
    {
        // arrange
        var sut = new AzureDevOpsPackage();

        // act
        await sut.RegisterServicesAsync(_container, _packageConfiguration);
        Action act = () => _container.Verify(VerificationOption.VerifyAndDiagnose);

        // assert
        act.Should().ThrowExactly<InvalidOperationException>();
    }

    [Fact]
    public void ExistingVersion2Configuration_ShouldDefaultRefreshOnShowToFalse()
    {
        var settings = JsonConvert.DeserializeObject<AzureDevopsConfigV2>("{}");
        settings.Should().NotBeNull();
        settings!.RefreshOnShow.Should().BeFalse();
    }

    [Fact]
    public async Task RegisterServices_ShouldUseConfiguredProjectAndIntervals()
    {
        var settings = new AzureDevopsConfigV2
            {
                DefaultProjectId = "my-project",
                IntervalUpdatePullRequests = TimeSpan.FromMinutes(2),
                IntervalUpdateProjects = TimeSpan.FromHours(1),
                RefreshOnShow = true,
            };
        A.CallTo(() => _packageConfiguration.GetConfigurationVersionAsync()).Returns(2);
        A.CallTo(() => _packageConfiguration.LoadConfigurationAsync<AzureDevopsConfigV2>()).Returns(settings);
        RegisterExternals(_container);

        await new AzureDevOpsPackage().RegisterServicesAsync(_container, _packageConfiguration);

        var configuration = _container.GetInstance<IAzureDevopsConfiguration>();
        configuration.DefaultProjectId.Should().Be(settings.DefaultProjectId);
        configuration.IntervalUpdatePullRequests.Should().Be(settings.IntervalUpdatePullRequests);
        configuration.IntervalUpdateProjects.Should().Be(settings.IntervalUpdateProjects);
        configuration.RefreshOnShow.Should().BeTrue();
        A.CallTo(() => _packageConfiguration.PersistConfigurationAsync(A<AzureDevopsConfigV2>._, 2)).MustNotHaveHappened();
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-1)]
    [InlineData(4294967295L)]
    public void Configuration_ShouldRejectUnsupportedRefreshInterval(long milliseconds)
    {
        var settings = new AzureDevopsConfigV2 { IntervalUpdateProjects = TimeSpan.FromMilliseconds(milliseconds), };
        Action act = () => _ = new AzureDevopsConfiguration(settings);
        act.Should().ThrowExactly<ArgumentOutOfRangeException>().WithParameterName(nameof(settings.IntervalUpdateProjects));
    }

    private void RegisterExternals(Container container)
    {
        container.RegisterInstance(_appSettingsService);
        container.RegisterSingleton(A.Dummy<ILogger>);
        container.RegisterInstance(A.Fake<IApplicationEvents>());
    }
}