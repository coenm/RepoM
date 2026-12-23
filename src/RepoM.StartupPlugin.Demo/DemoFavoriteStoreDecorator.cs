namespace RepoM.StartupPlugin.Demo;

using System;
using System.Collections.Generic;
using RepoM.Core.Repositories.Favorite;

public sealed class DemoFavoriteStoreDecorator : IFavoriteStore
{
    private string[] _favorites = [DemoRepositories.PRIMARY_SAFE_PATH, ];

    public DemoFavoriteStoreDecorator(Func<IFavoriteStore> decoratee)
    {
        _ = decoratee;
        ArgumentNullException.ThrowIfNull(decoratee);
    }

    public IReadOnlyList<string> Load() => [.. _favorites,];

    public void Save(IReadOnlyList<string> favorites)
    {
        ArgumentNullException.ThrowIfNull(favorites);
        _favorites = [.. favorites, ];
    }
}
