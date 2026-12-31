namespace RepoM.ActionMenu.Core.Tests.Yaml.Serialization;

using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using FakeItEasy;
using AwesomeAssertions;
using RepoM.ActionMenu.Core.ActionMenu.Model.ActionMenus.Command;
using RepoM.ActionMenu.Core.ActionMenu.Model.ActionMenus.Executable;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using RepoM.ActionMenu.Core.Misc;
using RepoM.ActionMenu.Core.Model;
using RepoM.ActionMenu.Core.Yaml.Model;
using RepoM.ActionMenu.Core.Yaml.Model.ActionContext.SetVariable;
using RepoM.ActionMenu.Core.Yaml.Serialization;
using RepoM.ActionMenu.Interface.ActionMenuFactory;
using RepoM.ActionMenu.Interface.YamlModel;
using RepoM.Core.Plugin.Repository;
using RepoM.Core.Plugin.RepositoryActions.Commands;
using RepoM.Core.Plugin.RepositoryOrdering.Configuration;
using Scriban.Runtime;
using VerifyXunit;
using Xunit;

public class ActionMenuDeserializerTests
{
    private readonly FixedTemplateParser _templateParser = new();
    private readonly IEnumerable<IKeyTypeRegistration<IMenuAction>> _registrations = [];
    private readonly ActionMenuDeserializer _sut;

    public ActionMenuDeserializerTests()
    {
        _sut = new ActionMenuDeserializer(_registrations, _templateParser, NullLogger.Instance);
    }

    [Fact]
    public void Ctor_ShouldThrow_WhenArgumentNull()
    {
        // arrange
        IEnumerable<IKeyTypeRegistration<IMenuAction>> keyTypeRegistrations = A.Fake<IEnumerable<IKeyTypeRegistration<IMenuAction>>>();
        ITemplateParser templateParser = A.Dummy<ITemplateParser>();
        ILogger logger = A.Dummy<ILogger>();
        
        // act
        Func<ActionMenuDeserializer> act1 = () => new ActionMenuDeserializer(keyTypeRegistrations, templateParser, null!);
        Func<ActionMenuDeserializer> act2 = () => new ActionMenuDeserializer(keyTypeRegistrations, null!, logger);
        Func<ActionMenuDeserializer> act3 = () => new ActionMenuDeserializer(null!, templateParser, logger);

        // assert
        act1.Should().Throw<ArgumentNullException>();
        act2.Should().Throw<ArgumentNullException>();
        act3.Should().Throw<ArgumentNullException>();
    }

    [Fact]
    public async Task DeserializeContextRoot_ShouldHandleYaml_WhenContextCanBeDeserializedWithDefaultContextActionTypeConverter()
    {
        // arrange
        const string YAML = """
                            context:
                            - variable_name: 123
                            """;

        // act
        ContextRoot result = _sut.Deserialize<ContextRoot>(YAML);

        // assert
        ContextActionSetVariableV1 contextActionSetVariable = result.Context!.Single().Should().BeOfType<ContextActionSetVariableV1>().Subject;
        contextActionSetVariable.Value.Should().BeOfType<string>();
        await Verifier.Verify(contextActionSetVariable);
    }

    [Theory]
    [InlineData("command@1", "command", "explicit")]
    [InlineData("command@1", "command", "defaults")]
    [InlineData("command@1", "command", "none")]
    [InlineData("command@1", "command", "template")]
    [InlineData("command@1", "command", "empty-template")]
    [InlineData("command@1", "command", "empty")]
    [InlineData("command@1", "command", "whitespace")]
    [InlineData("executable@1", "executable", "explicit")]
    [InlineData("executable@1", "executable", "defaults")]
    [InlineData("executable@1", "executable", "none")]
    [InlineData("executable@1", "executable", "template")]
    [InlineData("executable@1", "executable", "empty-template")]
    [InlineData("executable@1", "executable", "empty")]
    [InlineData("executable@1", "executable", "whitespace")]
    public async Task DeserializeAndMap_ConfiguresVisualizedProcessOnlyWhenRequested(string type, string executableKey, string mode)
    {
        IActionToRepositoryActionMapper mapper = type == "command@1"
            ? new RepositoryActionCommandV1Mapper()
            : new RepositoryActionExecutableV1Mapper();
        var registration = A.Fake<IKeyTypeRegistration<IMenuAction>>();
        A.CallTo(() => registration.Tag).Returns(type);
        A.CallTo(() => registration.ConfigurationType).Returns(type == "command@1"
            ? typeof(RepositoryActionCommandV1)
            : typeof(RepositoryActionExecutableV1));
        var deserializer = new ActionMenuDeserializer([registration,], _templateParser, NullLogger.Instance);
        var yaml = $"""
            action-menu:
            - type: '{type}'
              name: Show output
              {executableKey}: git
              arguments: --version
            """;
        if (mode != "none")
        {
            yaml += mode switch
            {
                "template" or "empty-template" => "\n  visualizer: '{{ selected_visualizer }}'",
                "empty" => "\n  visualizer: ''",
                "whitespace" => "\n  visualizer: '   '",
                _ => "\n  visualizer: console",
            };
        }

        if (mode == "explicit")
        {
            yaml += "\n" + """
                  visualizer-options:
                    show-on-success: true
                    close-after-seconds: 0
                """;
        }

        var root = deserializer.Deserialize<ActionMenuRoot>(yaml);
        var context = new ActionMenuGenerationContext(_templateParser,
            A.Dummy<Core.Abstractions.OperatingSystem>(), [], [], deserializer, []);
        context.PushGlobal(new ScriptObject
        {
            ["selected_visualizer"] = mode == "empty-template" ? string.Empty : "console",
        });

        var actions = await mapper.MapAsync(root.ActionMenu!.Single(), context, A.Dummy<IRepository>())
            .ToListAsync(TestContext.Current.CancellationToken);

        var action = actions.Should().ContainSingle().Which;
        if (mode is "none" or "empty-template" or "empty" or "whitespace")
        {
            var shellCommand = action.RepositoryCommand.Should().BeOfType<StartProcessRepositoryCommand>().Subject;
            shellCommand.Executable.Should().Be("git");
            shellCommand.Arguments.Should().Equal("--version");
            return;
        }

        var command = action.RepositoryCommand.Should()
            .BeOfType<VisualizedProcessRepositoryCommand>().Subject;
        command.Executable.Should().Be("git");
        command.Arguments.Should().Be("--version");
        command.Visualizer.Should().Be("console");
        command.Options.ShowOnSuccess.Should().Be(mode == "explicit");
        command.Options.CloseAfterSeconds.Should().Be(mode == "explicit" ? 0 : 8);
    }
}