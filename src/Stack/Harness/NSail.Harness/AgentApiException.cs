// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Leonardo Porro and Emmanuel Arias. https://github.com/nsail-ar/nsail-stack

using NSail.Harness.Agents;

namespace NSail.Harness;

// A seat that ended with no verdict because its agent's API failed it or never answered: the
// provider's failure, as a GitHub call's is, never the story's. A builder, a reviewer or an analyst throws it
// once it said so on the story, and the loop ends the job on the provider.
public sealed class AgentApiException(AgentApiFailure failure, string? said)
    : ProviderException($"the agent's API {failure.Said}: {said ?? "no result"}", failure.Status)
{
    public AgentApiFailure Failure { get; } = failure;
}
