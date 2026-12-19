// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Leonardo Porro and Emmanuel Arias. https://github.com/nsail-ar/nsail-stack

namespace NSail.Telemetry;

/// <summary>An exception that happened somewhere else, carried only as the type's name and its
/// frames, so the log scrubber exports what the original would have shown: no message.</summary>
public interface IRemoteException
{
    string TypeName { get; }
}

sealed class BrowserException : Exception, IRemoteException
{
    readonly string _stack;

    public BrowserException(string typeName, string stack)
    {
        TypeName = typeName;
        _stack = stack;
    }

    public string TypeName { get; }

    public override string? StackTrace
    {
        get
        {
            return _stack.Length == 0 ? null : _stack;
        }
    }
}
