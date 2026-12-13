namespace RepoM.Plugin.AzureDevOps.Tests.ActionMenu.IntegrationTests;

using System.Collections.Generic;
using EasyTestFileXunit;
using System.Threading.Tasks;
using AwesomeAssertions;
using FakeItEasy;
using RepoM.ActionMenu.Core.TestLib;
using RepoM.ActionMenu.Interface.UserInterface;
using RepoM.Plugin.AzureDevOps.Internal;
using RepoM.Plugin.AzureDevOps.RepositoryCommands;
using VerifyXunit;
using Xunit;

public class AzureDevopsCreatePrV2Tests : IntegrationActionTestBase<AzureDevOpsPackage>
{
    public AzureDevopsCreatePrV2Tests()
    {
        IAzureDevOpsPullRequestService azureDevOpsPullRequestService = A.Fake<IAzureDevOpsPullRequestService>();
        Container.RegisterInstance(azureDevOpsPullRequestService);
    }

    [Fact]
    public async Task CreatePullRequestScenario01()
    {
        // arrange
        var content = await EasyTestFile.LoadAsText(TestFileSettings);
        AddRootFile(content);

        // act
        IEnumerable<UserInterfaceRepositoryActionBase> result = await CreateMenuAsync();

        // assert
        await Verifier.Verify(result, VerifySettings);
    }

    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    public async Task CreatePullRequest_ResolvesProjectFromActionOrConfiguration(int version)
    {
        var configuration = A.Fake<IAzureDevopsConfiguration>();
        A.CallTo(() => configuration.DefaultProjectId).Returns("default-project");
        Container.RegisterInstance(configuration);
        AddRootFile($$$"""
            action-menu:
            - type: azure-devops-create-pr@{{{version}}}
              name: Use default
              to-branch: develop
              pr-title: Example
            - type: azure-devops-create-pr@{{{version}}}
              name: Use empty template
              project-id: "{{ ' ' }}"
              to-branch: develop
              pr-title: Example
            - type: azure-devops-create-pr@{{{version}}}
              name: Override default
              project-id: "project-{{ repository.name }}"
              to-branch: develop
              pr-title: Example
            """);

        var actions = await CreateMenuAsync();
        actions.Should().SatisfyRespectively(
            action => AssertProject(action, "default-project"),
            action => AssertProject(action, "default-project"),
            action => AssertProject(action, "project-RepoM"));
    }

    private static void AssertProject(UserInterfaceRepositoryActionBase action, string expected)
    {
        var item = action.Should().BeOfType<UserInterfaceRepositoryAction>().Subject;
        var command = item.RepositoryCommand.Should().BeOfType<CreatePullRequestRepositoryCommand>().Subject;
        command.ProjectId.Should().Be(expected);
    }
}