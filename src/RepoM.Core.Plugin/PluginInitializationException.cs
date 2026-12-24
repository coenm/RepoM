namespace RepoM.Core.Plugin;

using System;

public class PluginInitializationException : Exception
{
    internal PluginInitializationException(string message) : base(message)
    {
    }
}