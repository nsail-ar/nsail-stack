// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Leonardo Porro and Emmanuel Arias. https://github.com/nsail-ar/nsail-stack

namespace NSail.Harness;

// A board, a repository or a lock refused or failed a call: what a job may catch and carry on from.
// Status is the provider's own code when it has one (an HTTP status for a web API); RateLimitRemaining
// is the calls its rate limit still allowed when it answered, when it says.
public class ProviderException(string message, int? status = null, long? rateLimitRemaining = null, TimeSpan? retryAfter = null, Exception? inner = null) : Exception(message, inner)
{
    // How long the provider asked callers to wait, when it limited the call.
    public TimeSpan? RetryAfter { get; } = retryAfter;

    public int? Status { get; } = status;

    public long? RateLimitRemaining { get; } = rateLimitRemaining;

    // The provider's own failure answered under a status that does not say so (GitHub's INTERNAL in a
    // 200): held as a 5xx is.
    public bool Unavailable { get; init; }

    // A merge refused only because its target branch moved during the call: the same call may be accepted
    // when sent again.
    public bool BaseMoved { get; init; }

    // What a 2xx answer that failed the call named, by key: closed values, so they reach the log store
    // beside the status where the provider's body cannot.
    public IReadOnlyList<KeyValuePair<string, Enum>> Answered { get; init; } = [];
}
