// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Leonardo Porro and Emmanuel Arias. https://github.com/nsail-ar/nsail-stack

namespace NSail.Harness.Api;

// Read: a running job's own read token, from the machine itself (the read door, ReadDoors).
public enum HarnessAccess { Control, Lease, Open, Read }

// What a message's route asks of its caller. A message without it needs the control token.
[AttributeUsage(AttributeTargets.Class)]
public sealed class HarnessAccessAttribute(HarnessAccess access) : Attribute
{
    public HarnessAccess Access { get; } = access;
}
