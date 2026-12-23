namespace RepoM.App.Tests.ViewModels;

using System;
using System.Collections.Generic;
using System.Linq;
using AwesomeAssertions;
using FakeItEasy;
using RepoM.Api.Git;
using RepoM.Core.Repositories.Favorite;
using RepoM.Core.Repositories.Model;
using RepoM.Core.Repositories.Monitoring;
using RepoM.UI.ViewModels;
using Xunit;

public class WorktreeFamilyProjectionTests
{
    private static readonly IComparer<RepositoryViewModel> _comparer =
        Comparer<RepositoryViewModel>.Create((left, right) => StringComparer.Ordinal.Compare(left.Name, right.Name));

    [Fact]
    public void FilteredChild_KeepsParentAndRestoresCollapsedState()
    {
        using var parent = Create("primary");
        using var matching = Create("alpha", parent.Path);
        using var other = Create("beta", parent.Path);
        parent.AreWorktreesExpanded = false;
        var items = new[] { other, parent, matching };

        var filtered = WorktreeFamilyProjection.Create(items, item => item.Name == "alpha", _comparer, true);

        filtered.Select(item => item.Name).Should().Equal("primary", "alpha");
        parent.IsContextOnly.Should().BeTrue();
        parent.ShowAllWorktrees = true;
        WorktreeFamilyProjection.Create(items, item => item.Name == "alpha", _comparer, true)
            .Select(item => item.Name).Should().Equal("primary", "alpha", "beta");
        WorktreeFamilyProjection.Create(items, _ => true, _comparer, false)
            .Select(item => item.Name).Should().Equal("primary");
        parent.ShowAllWorktrees.Should().BeFalse();
    }

    [Fact]
    public void Families_AreSortedByParentThenByChild()
    {
        using var first = Create("a");
        using var second = Create("b");
        using var late = Create("z", first.Path);
        using var early = Create("c", first.Path);

        var rows = WorktreeFamilyProjection.Create([second, late, first, early], _ => true, _comparer, false);

        rows.Select(item => item.Name).Should().Equal("a", "c", "z", "b");
    }

    private static RepositoryViewModel Create(string name, string? primary = null)
    {
        string path = $@"C:\repos\{name}";
        var info = new RepositoryInfo { Path = path, SafePath = path, Name = name, WorktreePrimaryPath = primary };
        return new RepositoryViewModel(info, A.Fake<IFavoriteService>(), A.Fake<IRepositoryMonitoringService>(), A.Fake<IRepositoryMonitoringEvents>());
    }
}
