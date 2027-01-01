// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Leonardo Porro and Emmanuel Arias. https://github.com/nsail-ar/nsail-stack

using System.Globalization;

namespace NSail.Harness.Lanes;

// The kernel's pressure stall information over the last minute (`avg60`, percent of time): memory
// `full` (every task stalled waiting for memory) and CPU `some` (at least one runnable task waiting);
// and the memory the machine has (`MemTotal`) and could still give without swapping (`MemAvailable`),
// in MB. Any is null when the kernel does not report it.
public sealed record PressureReading(double? MemoryFull, double? CpuSome, double? AvailableMb = null, double? TotalMb = null);

public interface IPressure
{
    // Null where the machine reports no pressure (Windows, a kernel without PSI): nothing is held then.
    PressureReading? Read();
}

// Reads /proc/pressure/{memory,cpu} and /proc/meminfo on each call: a file read, no sampling.
public sealed class ProcPressure(string root = "/proc/pressure", string meminfo = "/proc/meminfo") : IPressure
{
    public PressureReading? Read()
    {
        try
        {
            var memory = Avg60(Path.Combine(root, "memory"), "full");
            var cpu = Avg60(Path.Combine(root, "cpu"), "some");
            var (available, total) = Memory(meminfo);
            return memory is null && cpu is null && available is null && total is null ? null : new PressureReading(memory, cpu, available, total);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or FormatException)
        {
            return null;
        }
    }

    // A line reads `some avg10=0.00 avg60=0.00 avg300=0.00 total=0`.
    static double? Avg60(string file, string kind)
    {
        if (!File.Exists(file)) return null;
        foreach (var line in File.ReadLines(file))
        {
            var fields = line.Split(' ', StringSplitOptions.RemoveEmptyEntries);
            if (fields.Length == 0 || fields[0] != kind) continue;
            var avg = fields.FirstOrDefault(f => f.StartsWith("avg60=", StringComparison.Ordinal));
            return avg is null ? null : double.Parse(avg["avg60=".Length..], CultureInfo.InvariantCulture);
        }
        return null;
    }

    // A line reads `MemAvailable:   12345678 kB`.
    static (double? Available, double? Total) Memory(string file)
    {
        if (!File.Exists(file)) return (null, null);
        double? available = null, total = null;
        foreach (var line in File.ReadLines(file))
        {
            var fields = line.Split(' ', StringSplitOptions.RemoveEmptyEntries);
            if (fields.Length < 2) continue;
            if (fields[0] == "MemAvailable:") available = double.Parse(fields[1], CultureInfo.InvariantCulture) / 1024;
            else if (fields[0] == "MemTotal:") total = double.Parse(fields[1], CultureInfo.InvariantCulture) / 1024;
        }
        return (available, total);
    }
}

// Where a pressure reading saturates the machine (HarnessOptions.Pressure), and how many builds its
// memory holds at once and how wide.
public sealed class PressureOptions
{
    [FromOps(0, 100)]
    public double MemoryFull { get; set; } = 10;
    [FromOps(0, 100)]
    public double CpuSome { get; set; } = 80;

    // The memory kept free, in MB: with less available no new job starts and no new build turn is
    // granted, and the build turns are counted on what the machine has beyond it.
    [FromOps(0, 1024 * 1024)]
    public double MemoryFloorMb { get; set; } = 4096;

    // What one MSBuild node (or test host) of a build takes at its peak, in MB: a build takes it
    // once per node it runs at (Width).
    [FromOps(1, 1024 * 1024)]
    public double NodeMb { get; set; } = 3072;

    internal PressureOptions Copy()
    {
        return (PressureOptions)MemberwiseClone();
    }

    // Why the machine is saturated, with the reading and its bound; null when it is not or nothing was read.
    public string? Saturated(PressureReading? reading)
    {
        if (reading?.MemoryFull is { } memory && memory >= MemoryFull) return Said("memory full avg60", memory, "≥", MemoryFull);
        if (reading?.AvailableMb is { } available && available < MemoryFloorMb) return Said("memory available MB", available, "<", MemoryFloorMb);
        if (reading?.CpuSome is { } cpu && cpu >= CpuSome) return Said("cpu some avg60", cpu, "≥", CpuSome);
        return null;
    }

    // The build turns this machine grants now: the configured ones, no more than its memory beyond
    // the floor holds at BuildNodes nodes each (never under one: Width narrows that one), and none
    // beyond those held while the memory available is under the floor. With no reading, the configured
    // ones.
    public int Turns(int builds, int nodes, int held, PressureReading? reading)
    {
        var turns = Math.Max(1, builds);
        if (reading?.TotalMb is { } total)
        {
            var fit = (int)Math.Floor((total - MemoryFloorMb) / (NodeMb * Math.Max(1, nodes)));
            turns = Math.Min(turns, Math.Max(1, fit));
        }
        if (reading?.AvailableMb is { } available && available < MemoryFloorMb) turns = Math.Min(turns, Math.Max(1, held));
        return turns;
    }

    // The nodes one build runs at here: the configured ones, no more than the memory beyond the floor
    // holds, never under one. By the total memory, as the turns: where one whole build fits, its width
    // is the configured one. With no reading, the configured ones.
    public int Width(int nodes, PressureReading? reading)
    {
        var width = Math.Max(1, nodes);
        if (reading?.TotalMb is not { } total) return width;
        return Math.Min(width, Math.Max(1, (int)Math.Floor((total - MemoryFloorMb) / NodeMb)));
    }

    static string Said(string what, double read, string op, double bound)
    {
        var shown = what.EndsWith("MB", StringComparison.Ordinal) ? read.ToString("0", CultureInfo.InvariantCulture) : read.ToString("0.0", CultureInfo.InvariantCulture);
        return string.Create(CultureInfo.InvariantCulture, $"{what} {shown} {op} {bound:0.##}");
    }
}
