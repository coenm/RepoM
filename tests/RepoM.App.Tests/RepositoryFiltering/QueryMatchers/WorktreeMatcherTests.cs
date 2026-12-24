namespace RepoM.App.Tests.RepositoryFiltering.QueryMatchers;

using System.Collections.Generic;
using AwesomeAssertions;
using FakeItEasy;
using RepoM.Core.Plugin.Repository;
using RepoM.Core.Plugin.RepositoryFiltering.Clause.Terms;
using RepoM.UI.RepositoryFiltering.QueryMatchers;
using Xunit;

public class WorktreeMatcherTests
{
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void IsWorktree_MatchesOnlyLinkedCheckouts(bool isWorktree)
    {
        IRepository repository = A.Fake<IRepository>();
        A.CallTo(() => repository.IsWorktree).Returns(isWorktree);
        TermBase term = new SimpleTerm("is", "worktree");

        new WorktreeMatcher().IsMatch(in repository, in term).Should().Be(isWorktree);
    }

    [Fact]
    public void HasWorktrees_MatchesParentAndItsChildren()
    {
        IRepository parent = A.Fake<IRepository>();
        IRepository child = A.Fake<IRepository>();
        IRepository unrelated = A.Fake<IRepository>();
        A.CallTo(() => parent.HasWorktrees).Returns(true);
        A.CallTo(() => child.IsWorktree).Returns(true);
        A.CallTo(() => child.WorktreePaths).Returns((IReadOnlyList<string>)["child"]);
        TermBase term = new SimpleTerm("has", "worktrees");
        var matcher = new WorktreeMatcher();

        matcher.IsMatch(in parent, in term).Should().BeTrue();
        matcher.IsMatch(in child, in term).Should().BeTrue();
        matcher.IsMatch(in unrelated, in term).Should().BeFalse();
    }

    [Fact]
    public void UnrelatedTerms_AreNotHandled()
    {
        IRepository repository = A.Fake<IRepository>();
        TermBase term = new SimpleTerm("is", "bare");

        new WorktreeMatcher().IsMatch(in repository, in term).Should().BeNull();
    }
}
