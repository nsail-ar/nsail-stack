// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Leonardo Porro and Emmanuel Arias. https://github.com/nsail-ar/nsail-stack

namespace NSail.Harness;

// A setting Ops may change (OpsSettings), with the bounds a number it sends is held to. They judge
// what Ops sends, never the machine's own file. Every bound option carries this or MachineOwn.
[AttributeUsage(AttributeTargets.Property)]
public sealed class FromOpsAttribute(double floor = 0, double ceiling = double.MaxValue) : Attribute
{
    public const int Count = 1000;
    public const int YearOfSeconds = 31_536_000;
    public const int YearOfMinutes = 525_600;
    public const int YearOfHours = 8_760;
    public const int YearOfDays = 365;

    public double Floor => floor;
    public double Ceiling => ceiling;
}
