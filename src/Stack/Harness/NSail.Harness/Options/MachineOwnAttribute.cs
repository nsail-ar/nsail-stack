// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Leonardo Porro and Emmanuel Arias. https://github.com/nsail-ar/nsail-stack

namespace NSail.Harness;

// A setting, or a whole section, only the machine's own files set, and why.
[AttributeUsage(AttributeTargets.Property | AttributeTargets.Class)]
public sealed class MachineOwnAttribute(string why) : Attribute
{
    public string Why => why;
}
