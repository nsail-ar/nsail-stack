// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Leonardo Porro and Emmanuel Arias. https://github.com/nsail-ar/nsail-stack

namespace NSail.Harness.Tests;

// GitHub's own answers, as it wrote them. Each is a public constant: RecordedAnswersTests reads them all
// and refuses one that holds a token or a person's address.
static class RecordedAnswers
{
    public const string BadCredentials = """
        {
          "message": "Bad credentials",
          "documentation_url": "https://docs.github.com/rest",
          "status": "401"
        }
        """;

    public const string SecondaryLimit = """{"message":"You have exceeded a secondary rate limit. Please wait a few minutes before you try again."}""";

    public const string GraphQlLimited = """{"data":null,"errors":[{"type":"RATE_LIMITED","message":"API rate limit exceeded for user ID 1."}]}""";

    public const string GraphQlCutOnTime = """{"data":null,"errors":[{"message":"Something went wrong while executing your query. This may be the result of a timeout, or it could be a GitHub bug. Please include `0000:0000:0000:0000:0000` when reporting this issue."}]}""";

    // A mutation the schema does not hold: `updateRefs` sent without its preview's media type.
    public const string GraphQlUndefinedField = """{"errors":[{"path":["mutation UpdateRefs","updateRefs"],"extensions":{"code":"undefinedField","typeName":"Mutation","fieldName":"updateRefs"},"message":"Field 'updateRefs' doesn't exist on type 'Mutation'"}]}""";

    // What `updateRefs` says of a ref that points at a tag: the message alone was recorded.
    public const string RefAtATag = "Invalid object type tag, expected commit";

    // The parent asked of an issue that hangs under none, answered 404.
    public const string NoParent = """{"message":"No parent issue found","documentation_url":"https://docs.github.com/rest/issues/sub-issues#get-parent-issue","status":"404"}""";
}
