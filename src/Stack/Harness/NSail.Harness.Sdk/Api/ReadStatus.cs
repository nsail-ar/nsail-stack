// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Leonardo Porro and Emmanuel Arias. https://github.com/nsail-ar/nsail-stack

using NSail.Messaging;

namespace NSail.Harness.Api;

// The harness status as the read door answers it to a seat's MCP server: lanes, andon, locks, jobs.
[HarnessAccess(HarnessAccess.Read)]
[Http(Get, "api/harness/read/status")]
public class ReadStatus : IMessage<HarnessStatus>
{
}
