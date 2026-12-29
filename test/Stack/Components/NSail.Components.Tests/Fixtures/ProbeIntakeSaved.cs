// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Leonardo Porro and Emmanuel Arias. https://github.com/nsail-ar/nsail-stack

using NSail.Messaging;

namespace NSail.Components.Tests.Fixtures;

/// <summary>An event no region in the tests declares: publishing it must re-read nothing.</summary>
public sealed class ProbeIntakeSaved : IMessage
{
}
