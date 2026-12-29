// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Leonardo Porro and Emmanuel Arias. https://github.com/nsail-ar/nsail-stack

namespace NSail.Background;

// What a job is called in Background:JobTimeouts, the log lines and the nsail.job tag: its simple
// name, which the fleet's config and series already carry, unless another registered job shares
// it — then its full name, so two kits' jobs never share a budget or a series.
sealed class JobNames
{
    readonly Dictionary<Type, string> _names = [];
    readonly Dictionary<string, List<Type>> _shared = new(StringComparer.Ordinal);

    public JobNames(IEnumerable<Type> jobs)
    {
        foreach (var group in jobs.GroupBy(job => job.Name, StringComparer.Ordinal))
        {
            var types = group.ToList();

            if (types.Count > 1)
            {
                _shared.Add(group.Key, types);
            }

            foreach (var job in types)
            {
                // ToString and not FullName: a generic's full name carries its arguments'
                // assembly versions, which would rename the series on every release.
                _names[job] = types.Count > 1 ? job.ToString() : job.Name;
            }
        }
    }

    public string this[Type job] => _names.TryGetValue(job, out var name) ? name : job.Name;

    // A key by a simple name two jobs share would budget one of them by accident, so the host
    // does not start on it.
    public void Refuse(BackgroundOptions options)
    {
        foreach (var key in options.JobTimeouts.Keys)
        {
            if (_shared.TryGetValue(key, out var jobs))
            {
                throw new InvalidOperationException(
                    $"Background:JobTimeouts:{key} names {jobs.Count} registered jobs ({string.Join(", ", jobs)}); key each by its full name.");
            }
        }
    }
}
