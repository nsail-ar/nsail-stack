// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Leonardo Porro and Emmanuel Arias. https://github.com/nsail-ar/nsail-stack

using System.Diagnostics;
using NSail.Messaging.Runtime.UnitOfWork;
using NSail.Metadata;
using NSail.Problems;

namespace NSail.Telemetry;

/// <summary>The span every Mediator operation opens, and the closed list of what it is
/// allowed to carry. Nothing here reads a message's own members: a span says which
/// operation ran, who asked for it, how long it took and how it ended — an id, a timing and
/// a code — so there is no name, no document number and no clinical text for it to hand
/// over.</summary>
public static class MessageSpan
{
    public const string SourceName = "NSail.Messaging";

    public const string OutcomeTag = "nsail.outcome";

    public const string ProblemTag = "nsail.problem";

    /// <summary>Who asked, as the opaque id and never a display name, so it resolves to a
    /// person only where the install's own data already does. A SPAN attribute and never a
    /// metric's: a metric attribute is one series per distinct value, which a person's id
    /// would multiply without bound, while a span is a row that already exists. It is what
    /// the store is searched by when somebody asks why their own last action failed
    /// (<see cref="IFailureLog"/>), and without it that question has no answer.</summary>
    public const string UserTag = "nsail.user";

    const string WatchedKey = "commit-watched";

    /// <summary>Which rule refused, as the KEY its own sentence lives at — the first issue's
    /// code, narrowed by its source where it has one, which are StringManager's own two keys
    /// for a refusal joined into one tag. <see cref="ProblemTag"/> cannot answer this: every
    /// rule of the house refuses under the one Problem code "RuleViolation" and names itself on
    /// the issue, so the code alone cannot tell two rules apart. Both halves are written by the
    /// source — a rule's name, a field's, an entity's; the issue's MESSAGE, the one part free
    /// to quote the value that caused the refusal, stays out.</summary>
    public const string RuleTag = "nsail.rule";

    /// <summary>The exception's type on a crash — the counterpart of
    /// <see cref="ProblemTag"/>, which carries a refusal's code. A type's full name is
    /// written by the source, like a code is, and unlike the exception's message it cannot
    /// quote the value that broke.</summary>
    public const string FailureTag = "nsail.failure";

    public const string Succeeded = "ok";

    public const string Refused = "refused";

    public const string Failed = "failed";

    /// <summary>The caller went away (its token was cancelled: a client abort, a shutdown):
    /// neither a failure of the message nor an error status, so it stays out of failure rates.
    /// A cancellation the caller did not ask for, a dependency's timeout, is a failure.</summary>
    public const string Cancelled = "cancelled";

    static readonly ActivitySource _source = new(SourceName);

    /// <summary>Null when nobody is listening, which is every host that was handed no
    /// credential — the name is not even rendered in that case. A null user is an anonymous
    /// caller or a background job, and the tag is then absent rather than empty: a search for
    /// one person's own operations must not match the ones that were nobody's.</summary>
    public static Activity? Start(MetadataProvider metadata, Type messageType, Guid? userId)
    {
        ArgumentNullException.ThrowIfNull(metadata);
        ArgumentNullException.ThrowIfNull(messageType);

        if (!_source.HasListeners())
        {
            return null;
        }

        var activity = _source.StartActivity(NameFor(metadata, messageType), ActivityKind.Internal);

        if (userId is { } user)
        {
            // As the string the exporter would have converted it into anyway, so the tag's
            // value is a type the OpenTelemetry specification admits and is literally what a
            // search for this user matches on.
            activity?.SetTag(UserTag, user.ToString());
        }

        // Claimed here, before the handler can publish or send anything of its own, so the span
        // that holds the watch is the outermost send's and no other's.
        if (activity is not null
            && CommitWatch.TryWatch(commitFailure =>
            {
                if (commitFailure is not null)
                {
                    Fail(activity, commitFailure, CancellationToken.None);
                }

                activity.Dispose();
            }))
        {
            activity.SetCustomProperty(WatchedKey, true);
        }

        return activity;
    }

    public static void Succeed(Activity? activity)
    {
        activity?.SetTag(OutcomeTag, Succeeded);
    }

    /// <summary>Ends the span of a send whose handler returned. The outermost send's span stays
    /// open until its COMMIT settles, so a commit that fails is recorded on it; any other span
    /// ends here.</summary>
    public static void Close(Activity? activity)
    {
        if (activity is null)
        {
            return;
        }

        // A watched span is ended by the COMMIT's settling, not here.
        if (activity.GetCustomProperty(WatchedKey) is not true)
        {
            activity.Dispose();
        }
    }

    public static void Fail(Activity? activity, Exception exception, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(exception);

        if (activity is null)
        {
            return;
        }

        if (exception is OperationCanceledException && cancellationToken.IsCancellationRequested)
        {
            activity.SetTag(OutcomeTag, Cancelled);

            return;
        }

        // A problem of the system's own (a 5xx: an outage, a wiring bug) is a failure, not the
        // user's refusal.
        var refusal = exception as BusinessException;

        activity.SetTag(OutcomeTag, refusal is null or { Status: >= 500 } ? Failed : Refused);

        if (refusal is not null)
        {
            activity.SetTag(ProblemTag, refusal.Code);

            if (RuleOf(refusal) is { } rule)
            {
                activity.SetTag(RuleTag, rule);
            }
        }
        else
        {
            activity.SetTag(FailureTag, exception.GetType().FullName);
        }

        // Status without a description, and no RecordException: an exception message is the
        // one part of a refusal free to quote the value that caused it.
        activity.SetStatus(ActivityStatusCode.Error);
    }

    static string? RuleOf(BusinessException refusal)
    {
        if (refusal.Issues.Count == 0)
        {
            return null;
        }

        var issue = refusal.Issues[0];

        return string.IsNullOrWhiteSpace(issue.Source) ? issue.Code : $"{issue.Code}.{issue.Source}";
    }

    /// <summary>"{Area}.{Feature}.{Object}" — the same rendering the security gate names a
    /// message by, not MetadataProvider.KeyFor, which is the localization one and drops
    /// Feature: a span name that could not tell Directory.Parties from Directory.Contacts
    /// would collapse both into one operation.</summary>
    public static string NameFor(MetadataProvider metadata, Type messageType)
    {
        ArgumentNullException.ThrowIfNull(metadata);
        ArgumentNullException.ThrowIfNull(messageType);

        var m = metadata.Get(messageType);

        return string.Join('.', new[] { m.Area, m.Feature, m.Object ?? messageType.Name }.Where(s => s is not null));
    }
}
