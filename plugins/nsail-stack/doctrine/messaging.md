# Messaging

How messaging is used in NSail. Messages represent application intent: use them when they
express a clear action, decouple sender and receiver, and make the flow readable — for
coordinating modules, application commands and queries, domain or UI events, and crossing
boundaries (UI → API, module → module). Do not use them for purely local logic, where a
direct method call is simpler, or where they only add indirection.

---

## Core abstractions

| Type | Role |
|---|---|
| `IMessage` | Marker for a message without a return value |
| `IMessage<TResult>` | Marker for a message that produces a result |
| `IHandler<TMessage>` | Handles a message without a result |
| `IHandler<TMessage, TResult>` | Handles a message with a result |
| `Mediator` | Runtime entry point for Send, Publish, Subscribe |
| `ISender<TMessage>` | Transport sender (`HttpSender` on clients, `InProcessSender` on the handler's host) |
| `MessageRegistry` | Names every message the composition knows, and resolves a name back to its type |
| `PackReplayer` | Sends a pack of serialized messages, in order, through the Mediator |

Handlers are registered via `[Injectable]` and source generation ([generation.md](generation.md)).

---

## Mediator

```csharp
await mediator.Send(new CreatePrescription { ... });
var prescription = await mediator.Send(new GetPrescription { Id = id });
await mediator.Publish(new PrescriptionCreated { ... });

using var sub = mediator.Subscribe<PrescriptionCreated>(msg => { ... });
```

- **Send** — request/response: one logical handler, optional return value, deterministic
  execution. Use when there is a clear owner of the action.
- **Publish** — event-style: zero to many subscribers, no single owner, no response.
- **Subscribe** — temporary listeners, especially in UI; scoped via `IDisposable`, must
  not leak subscriptions.

---

## In-process vs remote

The same message type is the contract on both sides of HTTP. Server: `[Http]` on the
message → generated minimal API endpoints. Client: `[Generated(Http.Clients)]` → generated
`HttpSender`s registered as `ISender<TMessage>`; the named `HttpClient` they use is derived
from the declaring class's Area, not declared. Attributes and generator details:
[generation.md](generation.md).

`Mediator.Send` always resolves an `ISender`. Which sender is registered is a composition
decision per host, never an implicit fallback:

| Context | Registration | Mechanism |
|---|---|---|
| Host that owns the handlers (server, incl. prerender) | `[Generated(Http.InProcess)]` via `Add{Kit}WebApi` | `Mediator` → `SendPipeline` → `InProcessSender` → `IHandler` |
| Remote client (Wasm, external) | `[Generated(Http.Clients)]` via `Add{Kit}HttpClients` | `Mediator` → `SendPipeline` → `HttpSender` → HTTP → server endpoint → handler |

Both targets scan the same `[Http]` messages — `Http.InProcess` is the local counterpart of
`Http.Clients`. No sender registered → `SenderNotFound`; two
→ `MultipleSenders`. The durable queue registers its producer as the sender **everywhere,
including the handler's own host** — a queue is a semantic contract (durability, retry), not a
location boundary. Its messages declare `[Queue]` instead of `[Http]`, so they are excluded
from the HTTP targets by construction and a Wasm or external client cannot send one at all
(see The durable queue).

Client hosts get the host's own origin for every named client automatically; the
`HttpClients` section in `appsettings.json` is an override for kits that live elsewhere,
not a list to maintain.

---

## A use case's own notice is fire-and-forget; a channel a caller must confirm is not

A handler whose outcome is already saved before its notice goes out (an order, a sale, a
delivery confirmed) sends the notice through `DeferredWork` (`NSail.Background`), never
awaited inline — the vendor is SMTP or Meta's Graph API, and the operation has no reason to
wait on either. `WorkOrderNotices.Send` (Optical) is the shape to copy:
`DeferredWork.Enqueue(kind, tenant, work)` returns immediately; the runner owns its own
scope, re-enters the tenant, **runs in the install's default language** the way a job's loop
does (data-tenancy.md, Background jobs — a queue sets no culture either, and an item that ran
invariant found no WhatsApp template in a language nobody has), applies a 30s timeout and emits a
`nsail.deferred.work.completed` metric (tagged by kind and outcome), so a failure stays
visible without a task panel. This is NOT `[Queue]`: it is in-process and not durable, so a
crash or a host stop between Enqueue and pickup loses the notice — accepted because the operation
already persisted the fact that mattered. What must survive a crash is a `[Queue]` command instead
(see The durable queue); converting a notice to one is a decision per notice, not a default.

**A notice about something THIS operation wrote enqueues through `AfterCommit`, not from inside
the handler.** The runner owns its own scope and connection, so a row the operation has not
committed yet is a row the queued work cannot see — and the notice's own reads (the recipient's
consent, above all) answer as if the person did not exist, which the channel reports as
`Untried` and nobody reads. `PartyHandler.Invite` is the shape: read every value on the live
scope, then `AfterCommit.Register` an enqueue, which the outermost send drains the instant the
unit commits (the rule, and the seam, below under the ambient unit of work). The bar is whether
the queued work has to **read** a row this operation wrote: `WorkOrderNotices` and
`ClientInvitations` enqueue directly, because everything theirs travels as a value and the
person they write to was on file long before.

**A caller that must KNOW the message reached the vendor before it answers the person does
not defer** — it calls `ChannelManager.Send` directly and awaits the `ChannelOutcome`, as a
2FA code (`SecondFactorManager`) or a channel verification (`ChannelVerifier`) does:
`Sent` is a fact the caller's answer depends on ("we sent you a code" vs "we could not
reach you"), and the `Reason` beside it is the refusing road's own sentence for the person
who triggered the send, so the only account of why nothing left is no longer the container
log. A deferred notice gets the same outcome and has nobody to tell it to; it reads `Sent`
and stops. The fold over a person's several addresses, and which screens report it, are in
inventory-kits.md (nsail: `docs/agents/inventory-kits.md`) (Channels).
The two paths share one `ChannelManager`, undisturbed by each other — a use case wanting
the fast lane reaches for `DeferredWork` itself; the shared sender does not grow a mode.

---

## Naming a message, and replaying a pack of them

**`MessageRegistry` (`NSail.Messaging.Runtime`) is the one door from a message's name to its
type.** The key is the permissions rendering of the metadata — `{Area}.{Feature}.{Object}` —
and the set comes from the **generator, never a DI scan**: the `Policies.Handlers` target
emits a `MessageRegistration` beside each `PolicyHandlerFactory`, so the server and the
WebAssembly client (which registers no handler) hold the identical registry, save the one door the Stack opens
for the browser's own error report (its holder lives in the server project, so the Sdk the client
downloads stays free of `NSail.Security`; [permissions.md](permissions.md) says why). A scan would
hand the client an empty one exactly where the policy editor needs the keys.
`AddMessageRegistry()` composes it; `AddMessaging` and `AddSecurity` both call it.

`SecurityManager` **consumes** the registry (expands wildcards, hydrates handlers against
it) but does not own it: a caller that only wants name→type must not reach through the
security layer.

A message names itself three ways, and each is derived: the registry key is its name,
`WireSchema.For(type)` (types.md, Serialization) is the shape of its body, and the
`{key}.Permission` string is its label in each language — the three things a catalog built
for an author outside C# (a policy editor, a pack, a tool-using model) reads, none of them
written by hand.

**A pack is a curated, replayable list of message invocations**, with exactly one envelope:

```json
{
  "name": "...",
  "description": "...",
  "steps": [ { "message": "{Area}.{Feature}.{Message}", "body": { ... } } ]
}
```

`PackReplayer.Replay` sends the steps in order, resolving each name through the registry and
deserializing each body with `JsonOptions.Wire`. It knows nothing about what a pack contains
and does not find the file — **the owner hands it over**, which keeps an app's packs the
app's. A step answering `AlreadyExists` counts as `Skipped`, so a retry after a partial run
resumes. `PackFailure` sets what a real failure does — `Stop` ends at the first, `Collect`
reports every row — and the caller turns the errors into its own `Problem`; the replayer
names none. Each step is sent with `SendApart`, an operation of its own, so a caller inside a
handler never joins the steps into its transaction nor lets one failed step poison the rest.

---

## The ambient unit of work

**One in-process operation is one transaction.** The outermost `Mediator.Send` that resolves
to `InProcessSender` opens a service scope and a transaction (save a message that waits outside
the unit, below); every send nested inside it — at any depth, save one sent apart (below) —
joins that scope, so the composing handler and everything it sends share one `DbContext`, one
connection and one transaction. It commits when
the outermost send's whole pipeline returns (including interceptor work after `next()`) and
rolls back entirely when anything escapes it. The commit takes no token: a caller that leaves
after the pipeline returned cancels nothing, because the work is done and a COMMIT cancelled in
flight leaves its outcome in doubt. Cancellation abandons only work not yet done — a handler
that observes it and throws rolls the operation back like any other failure.

**A composing handler writes nothing to get this.** `SaleHandler` sends `CreateVoucher`;
`WorkOrderHandler` sends `CreateSettlement` and `RegisterStockMovement`. The mechanism lives
once, in `AmbientUnitOfWork` (`NSail.Messaging.Runtime.UnitOfWork`), and travels by
`AsyncLocal` — the only channel a handler cannot forget to pass. The torn-transaction cases
(orphan rows, half-committed flows) are each pinned in `PipelineAtomicityTests`
(`NSail.Optical.Scenarios.Tests`).

The boundaries, each deliberate:

- **HTTP sends stay outside.** A send crossing a process boundary is a second operation by
  design; `HttpSender` is untouched. If a seam becomes a service, the outbox joins there. A
  `[Queue]` send is NOT outside: its producer writes a row through the operation's own
  `DbContext`, so it is an `IAmbientSender` like the in-process one — the durability is the
  point, and a row committed by a second transaction could outlive an operation that
  refused.
- **Every interceptor and validator runs inside the send's own unit** — outermost or nested.
  The pipeline asks the sender for the operation's scope *before* building anything:
  `InProcessSender` implements `IAmbientSender`, `SendPipeline.Execute` calls its `Run`
  first, and the interceptors, the message's DataAnnotations and every `IValidator` are
  constructed from the scope handed back — same scope, `DbContext` and transaction as the
  handler. (An `[OutsideUnitOfWork]` send's scope has no transaction to share: below.) So a
  rule's or interceptor's own writes are undone with everything else ("a refused document
  enrols nobody"). A transport sender implements nothing, owns no scope,
  and its pipeline is built from the caller's. Accepted consequence: the gate is an
  interceptor, so a send refused by `SecurityInterceptor` spends a `BEGIN`/`ROLLBACK` on an
  already-open connection — still before any handler, rule or query.
- **The transaction opens at the outermost scope, not at the first write.** There is no
  honest "first write" signal: an EF interceptor would have to be wired by every host (and
  lose atomicity when forgotten), and a guess from the message's shape would silently drop a
  command that returns a result. A read-only send pays one `BEGIN`/`COMMIT` on a connection
  it opens anyway.
- **A fork inside one operation is refused by name.** Two parallel sends from one handler
  would share a `DbContext` that survives neither — `ConcurrentSend` says so. Two
  *top-level* sends (two pages prerendering in one request) are separate operations with
  separate scopes, and so are two sends apart (below) started in parallel, and two sends an
  `[OutsideUnitOfWork]` handler starts in parallel (below).
- **Within its own operation, a handler says one thing about the unit: `AfterCommit`** (to start
  one of its own, it sends apart: below) — `Register(work)` on the scoped `AfterCommit`
  (`NSail.Messaging.Runtime.UnitOfWork`), drained once by the outermost send right after
  `Commit` and never after a `Rollback`. It suppresses nothing and inspects nothing: it is the
  transactional on-commit hook, for work that must not race the rows this operation has not
  committed yet. It belongs to the *operation* — a nested send registers on the outermost one's
  instance, so a composing handler's registrations drain together with its inner handler's. A
  registration that throws is logged and swallowed: the answer the caller is waiting for is
  about a commit that stood, and raising would report a failure for a save that did not fail.
  `RegisterOrRun(work, token)` is the same hook for a producer that cannot know whether its
  caller is an operation: it registers inside one and runs at once outside (`PushPublisher`).
  `PartyHandler.Invite` is the shape for a notice, whose `DeferredWork.Enqueue` the runner would
  otherwise win the race against — see the fire-and-forget section above.
  **Registered work is gated as the caller's own**, whoever registered it, a reaction included:
  a send she holds no grant for is refused, and the refusal reaches only the log. A derived send
  is marked inside the work, `Register(() => DelegatedSend.Run(() => _mediator.SendApart(…)))`,
  and a delegation opened there runs under the gate's verdict in force where the work was
  registered ([permissions.md](permissions.md), Evaluation). The verdict crosses to the drain
  through an `IAfterCommitCarrier`; nothing else on the registering flow does, or the work would
  join an operation already closed or pass the gate as a reaction.
- **A batch of independent operations sends each item with `Mediator.SendApart`.** The send
  starts with no unit on its flow, so it opens a scope, a `DbContext` and a transaction of its
  own, commits when it returns, and drains its own `AfterCommit` there. A refused item undoes
  only its own work: the batch sees the exception and goes on, and nothing the item tracked
  reaches the batch's next save. A thousand items cost a thousand times one, because no context
  accumulates them. Everything else on the flow still reaches it — the session (including one
  the caller assigned on a scope of its own), the tenant, the gate's verdict — so the gate
  judges it as it judges a nested send, delegated or not; its headers are the call's, as
  `Send`'s are. A plain `Send` after it still joins the batch.
  **The limit:** only for items that are each an operation on their own — a row a person would
  re-run alone. Never for steps of one operation that must stand or fall together; those use
  `Send`, and a step sent apart would outlive a refusal of the rest (the torn transactions above).
  A plain `Send` from a scope the caller opened does NOT do this: the ambient travels by flow,
  not by scope, so it joins. The item commits on its own connection while the batch's
  transaction is still open, so it cannot see the batch's uncommitted rows, and one that writes
  a row the batch already locked deadlocks it — the batch is awaiting the item, so the wait
  ends only at the database's lock or statement timeout, and never where none is set: the batch
  writes what is its own after its items, or not at all. Pinned by `AmbientUnitOfWorkTests`
  and `SendApartTests` (`NSail.Data.Tests`, Postgres).
- **A handler that waits on another system runs outside the unit: its message is marked
  `[OutsideUnitOfWork]`** (`NSail.Messaging.Annotations`) — a model's API answering over several
  turns, reading the application through nested sends between them. A transaction held across
  that wait pins a pooled connection "idle in transaction" for as long as the other system
  takes, and enough of them drain the pool and stall every screen. Its outermost send opens a
  scope and begins nothing, so its `DbContext` holds a connection only while a command runs; its
  handler's flow carries no unit, so each send it makes is an operation of its own, as one sent
  apart is — its own scope and transaction, committed where it returns, with the session, the
  tenant, the gate and its headers reaching it; two of them started at once are two operations,
  not a fork, and each takes a pooled connection of its own while it runs — a handler that
  fans out N of them holds N at once. Its own pipeline is unchanged: the gate, the DataAnnotations and every
  `IValidator` run on its scope before the handler and refuse as always. Its `AfterCommit`
  registrations run when the handler returns and never when it throws, and the span of its
  send closes there too: it has no `COMMIT` to watch.
  **What it gives up:** atomicity. Each save the handler makes, and each send, stands on its
  own, and a failure later in the handler undoes none of them — so it is only for a handler
  whose writes are each a fact on their own (a turn's usage recorded in a short send of its
  own); steps that must stand or fall together go in one send, or in a transaction the handler
  opens on its own context and closes before it waits again ([data.md](data.md)). The mark is the message's, never the
  caller's: whether a handler may hold a transaction across a wait is a property of the work.
  Sent from inside another operation, it joins that operation as any send does — the caller
  already holds the transaction, and running apart would tear the caller's operation. Not the
  rejected "open at the first write" (above): every other send keeps its transaction. Pinned
  by `AmbientUnitOfWorkTests` and `OutsideUnitOfWorkTests` (`NSail.Data.Tests`, Postgres).
- **Only a failure before the handler starts runs the operation again.** When the unit fails
  to begin — the connection opens or the transaction starts — and a store claims the failure
  (`IUnitOfWork.RetryAfter` — the database's is a server restarting under it:
  [data.md](data.md#a-database-restart)), the outermost send rolls back, waits what the store
  says, and runs again from the top on a fresh scope, `DbContext` and transaction: nothing of the
  caller's has run yet. **Once the handler has started, a failure reaches the caller**, a
  transient one included (a deadlock, a serialization failure, a session a restart ended): the
  rollback undoes the rows, but not a call to another system or an item sent apart, and running
  the handler again would make that call twice. The operation rolls back and the caller, or the
  queue's next attempt, decides whether to run it again. **Never past a commit** either: a commit
  that fails has its outcome in doubt and reaches the caller. A failure no store claims reaches
  the caller at once. Pinned by `AmbientUnitOfWorkTests`, `DeadlockTests` (`NSail.Data.Tests`,
  Postgres) and `PostgresRestartTests` (`NSail.Background.Tests`, Postgres).
- **There is otherwise no escape hatch** — no ambient to inspect, no way to suppress it (`CommitWatch`, the span's own view of the
  commit, is internal). A
  fact that does not belong to the operation, and is not a send, is written through a **scope of
  its own** (`CreateAsyncScope` — own `DbContext` used directly, own connection, committed where
  written). The bar: the write is about something the operation did not do and cannot undo.
  The three cases, each pinned by a test that finds its row standing:
  - `AccessTickets` (`NSail.Arca.WebApi`): WSAA issues an access ticket and refuses a second
    inside the twelve-hour window, so a ticket row rolled back with a refused invoice would
    leave the next attempt asking for a ticket the authority still counts as held
    (`ArcaAuthorizationTests.ARefusedDocumentLeavesTheAccessTicketStanding`).
  - `ArcaAttempts`: a CAE ARCA granted is granted whatever happens to the operation, so the
    request row is opened before it leaves and closed with the answer on its own connection
    — rolled back, the document would be unauthorized here and authorized there, and the
    next attempt would bill twice
    (`ArcaAuthorizationTests.AGrantNeverAppliedIsAppliedWithoutAskingAgain`).
  - `AssistantUsages` (`NSail.Assistant.WebApi`): the vendor charges for every call the tool
    loop made before the one that failed or was cancelled, so a question refused or
    abandoned after them still cost the install — rolled back, the bill would be lost with
    the refusal or the cancellation
    (`AssistantQuestionTests.AnEngineThatGaveUpLeavesTheUsageRowAndRefuses`,
    `APersonWhoLeftMidAnswerIsBilledAndReadsNoRefusal`).

A handler calling `SaveChanges` mid-flow keeps doing so: with a transaction already open, EF
stops wrapping each call in its own, so every save is visible to the rest of the operation
immediately and durable only at the outermost commit. Both halves are pinned —
`ApproveClaimResponse` reads the row `CreateClaimResponse` saved in the same flow, and a
refusal after them leaves neither.

Store side: `SetDefaultDbContext<T>()` registers `DbContextUnitOfWork` as the scope's
`IUnitOfWork` ([data.md](data.md)), and `HandlerHost` calls `AddUnitOfWork()` for the same
reason. A host with no store (a client, a Wasm host) has nothing to enlist.

---

## The durable queue

`[Queue]` on a command makes its send durable. The send is stored as a row through the
sending operation's own `DbContext` and so commits with it; the caller is answered the moment
that transaction commits; the same `IHandler` runs it afterwards. An operation that rolls back
queues nothing. One that commits has already queued it, so the handler runs even if the
process dies immediately after — the row is in Postgres, not in anybody's memory, and the next
process over that database delivers it.

**Only a command with no result.** A queued send answers "accepted", never the outcome, so
`IMessage<T>` is a build error (NSG014) and a screen that needs the outcome hears it through a
`[Pushed]` event. **Declared instead of `[Http]`, never beside it** (NSG015): both register an
`ISender`, which the pipeline could only refuse at runtime as `MultipleSenders`.

- **The queue is the row, and nothing new is deployed.** The default install queues on the
  database it already has and drains in this process. `Queue:Transport` names the brokers —
  `Postgres`, `RabbitMq`, `AmazonSqs`, `AzureServiceBus` — and refuses each by name at startup
  until the brokers' own story lands, so an install that reads as configured for one is told
  rather than quietly served the in-process queue.
- **The row keeps the sender's trace.** The `traceparent` of the sending `Activity` is stored in
  the headers column and the delivery span is its child; it is the sender's own and never a
  header a caller passed, and it is taken out before delivery, so a send with no headers still
  delivers `MessageContext` null.
- **Tenant-scoped like any other entity.** The row takes its column, its filter and its
  tenant-leading index from the model pass, so each tenant's queue is its own: under
  `SingleDb` the cell's database with the tenant in the column, under `MultiDb` the tenant's
  own database. The drain is a per-tenant background job, so the sweep, the install's default
  language and the suspended-tenant skip are the ones
  [data-tenancy.md](data-tenancy.md) already describes. `Background:JobsOff` stops the drain with
  every other job, so a copied queue is not delivered twice, and a message sent on that install
  waits in its row.
- **The actor travels, the gate does not run twice.** The envelope carries the actor's own ids
  and never a credential, and the drain re-enters them, so what the handler writes names the
  person who asked. The delivery itself is ungated — the grants were answered at the send, and
  a check made hours later would refuse, with nobody left to tell, a command the caller was
  already told was accepted ([permissions.md](permissions.md), Evaluation).
- **Everything else above the handler runs again.** The delivery builds the in-process
  pipeline, so the message's own DataAnnotations, every `IValidator<T>` and every interceptor
  answer a second time, inside the consumer's own unit of work — which is what makes a
  delivery as atomic as the send that stored it. The cost is the contract a `[Queue]` command
  signs: a rule that was true at the send and false hours later turns a command already
  answered "accepted" into retries and then a dead letter. A rule over state the delivery can
  find changed therefore belongs in the handler, where a refusal is that handler's own failure
  and not a second verdict on a message already accepted.
- **Retry, backoff, dead letter — the Stack's own, and configuration.** `Queue:MaxAttempts`,
  `Queue:Backoff` (doubling per attempt), `Queue:Interval`, `Queue:BatchSize` and `Queue:Lease`. A row that
  fails its last attempt is dead-lettered: it stays, unattempted until `QueueDeadLetters`
  requeues or purges it (a kit's operator message calls it), and it is counted on
  `nsail.queue.delivered` tagged by message and outcome — a meter and not a log line because
  `LogScrubber` drops the name out of an exported record, subscribed for every server host by
  `AddBaseWebApi`, since a counter nothing exports is the same silence
  (baseservices.md, *Telemetry*). A row whose type this process has no consumer for is not a
  failure: it stays pending, waits the longest rung, is not metered and does not spend its
  attempts. It waits for a process that registers **the name stored on the row**, so a rolling
  deploy delivers it with the full ladder; a message renamed or moved to another namespace
  leaves rows no process will ever register, and `QueueDeadLetters` does not reach them (they
  are pending, not dead-lettered): the Stack gives the operator no tool for them, so a rename
  of a `[Queue]` message waits until its pending rows have drained.
- **Queueing is a save point of the sending operation.** The producer writes its row with
  `SaveChangesAsync`, which saves the *context* and not one entity: everything the operation
  has tracked so far goes to the database with it, inside the operation's transaction. A
  handler that queues between two halves of a graph it is still assembling therefore meets
  that half-built graph's own constraints at the send, not at its own save. Assemble first,
  queue last — or save what is tracked before the send, which is the same thing said in the
  handler where the reader can see it.
- **A row is claimed before it is delivered.** One conditional update moves its
  `NextAttemptAt` out by `Queue:Lease`, and only the drain whose update changed the row delivers
  it, so drains over one database (a rolling deploy, a second replica) never deliver a row twice
  and a drain that loses one moves on to the next. The drain is a background job whose pass holds
  an advisory lock per tenant, so a sibling replica yields the pass instead of splitting its rows:
  a tenant's drain throughput is one replica's. A drain that dies mid-delivery leaves a row due
  again when the lease ends; a delivery slower than the lease can run twice, so the lease outlasts
  the slowest handler.
- **Delivery is at least once.** A process that dies between a handler's commit and the pass
  that deletes its row delivers that row again. The alternative — delete first — loses the
  work, which is the one thing a durable queue may not do.
- **A delivery's retry is the queue's own attempt.** A delivery is an outermost send, so a
  failure inside its handler — a transient one included — is one failed attempt, backed off and
  dead-lettered after the last; no retry runs inside it, so `Queue:MaxAttempts` is how many times
  the handler runs. Pinned by `QueueDeliveryLoopTests` (Postgres).

An opt-in like the interceptor, and the generated holder is the opt-in: it composes the queue
whether or not the kit has reached its first `[Queue]` message yet, and a kit declares that
holder with that first message. A product composing no kit that has one gains no table and its
migration chain does not move.

---

## Events (Publish/Subscribe)

Something happened and others react: `Mediator.Publish`. The past participle names the event
(naming.md); **where it lives says who it is for**, and neither kind carries `[Http]`:

- A **UI event** ("a party was saved, refresh the list") lives in the **`*.Shared`** project —
  it never leaves the client process. Example: `PartySaved` in `NSail.Directory.Shared`.
  Pages and partials subscribe via `NsPartial.Subscribe<TMessage>(handler)` — it marshals to
  the renderer and unsubscribes when the component unloads (backed by `NsComponent.Using`). A
  region that only re-reads on the event declares it in `NsLoad`'s `ReloadOn` instead
  ([hosts.md](ui/hosts.md), *NsLoad*).
- A **domain event** ("an appointment completed; the app decides whether that bills") lives in
  the **Sdk** — it crosses module boundaries inside the host, not the wire, so another kit or
  the app handles it referencing only the contract. Consumers declare an ordinary
  `[Injectable]` `IHandler<TEvent>`; `InProcessPublisher` invokes every registered handler
  plus every subscription, one after another on the publisher's scope (so two that send or share a
  `DbContext` never collide). A listener that throws does not stop the rest; one failure is rethrown
  as is, several as an `AggregateException` — except cancellations and `BusinessException`s only,
  which end as the first of them, because the HTTP layer, the client runner and the queue classify
  by exception type and cannot see inside an aggregate. A publish with N subscribers pays the sum
  of their work, not the longest. Example: `AppointmentCompleted` in `NSail.Scheduling.Sdk`.
- The producer publishes after the operation succeeds:
  `await Mediator.Publish(new PartySaved { Id = ... })`.
- In-process publish is always available: `AddMessaging` registers `IPublisher<>` →
  `InProcessPublisher<>`. Publish is broadcast — future transport publishers coexist (no
  exclusivity, unlike senders).
- **A publish is not gated, and neither is what it causes.** `PublishPipeline` enters
  `AmbientPublish` around the broadcast, so the event, every subscriber and everything they
  send run without consulting the caller's grants: a reaction carries out a decision already
  authorized. It is entered structurally and stops at a process boundary. Full rule and the
  DI boundary it rests on: [permissions.md](permissions.md) (Evaluation, point 3).

### A mutation review checks both ends of the event, not just the write

This is the pub/sub case of testing.md ruling 12 (every surface that agreed with the old
truth is asked whether it still does).

**A published event with no subscriber is a surface that will not update, and it fails in
silence** — no error, no red test, just a screen that stopped telling the truth. Example:
`CloseTillPage` published `TillSessionSaved` correctly, but `TillCard` (the dashboard card)
never subscribed, so a closed caja kept showing OPEN with a button offering to close it
again; the fix was the one-line `Subscribe<TillSessionSaved>` every sibling already had.

**When a message ships that mutates something a screen renders, name every surface that reads
that data and confirm each one is subscribed — not just that the write side publishes.** For
dashboard cards this is a mechanism (`CardSubscriptionTests`, hosts.md); everywhere else it
is a review habit.

**A UI event a card can hear is published by a PAGE, in a `*.Shared` project.**
`Subscriptions<>` is scoped, so a publish from a background job — or any handler in its own
scope — reaches no subscription a component made (different scopes and, on WebAssembly,
different processes). So the Sdk's domain events (`AppointmentPlaced`, `HolidayWithdrawn`) do
not wake a card, and a card must not be written as though they might — unless the event is
`[Pushed]` (below). A card whose data only a server job changes hears nothing, and says so
where its exemption is written.

**A door that moves ANOTHER kit's ledger publishes that kit's event too.** A cobro reaches the
books through Cobrar Venta (Sales) and Cobrar OT (Optical) as well as Nuevo Cobro
(Accounting), and Accounting's cards may not reference either kit — so those doors publish
Accounting's `BooksPosted` beside their `SaleSaved`/`WorkOrderSaved`, as the Sales and Optical
doors that move goods publish Products' `StockChanged`. Both carry no id on purpose: what
changed is a balance or a shelf nobody holds, and the only honest reaction is to ask again.
Where doors share a seam, the seam publishes: `TillGate.Through` (which every act settling
against a drawer passes) publishes `BooksPosted`, so a new cobro door cannot forget.

NSail deliberately does not adopt a store, cache layer or observable graph to make this
automatic: it would cost a layer every reader must learn before finding out what refreshes
and why, on top of state that already lives correctly in a page's fields. A general
"something was saved" subscription is ruled out for the same reason — one event fired at
twenty cards is twenty reads, a poll wearing an event's clothes. The cost of a missed check
is a stale card, caught by someone looking at the screen.

### Pushed to clients

**A server-side publish of a `[Pushed]` event also reaches every open client signed in to the
same tenant**, published again through the client's own Mediator. A screen hears it with the
`Subscribe` it already uses; nothing in a page, a card or a kit's client code names a transport.

- **The declaration rides the event** (`[Pushed]`, `NSail.Messaging.Annotations`), as `[Http]`
  and `[Throttled]` ride theirs. Nothing is registered per event, and nothing is pushed that
  did not say so.
- **It is generated, per kit, at both ends** (generation.md, `Push.Publishers` /
  `Push.Clients`), and neither end names a transport. The server end registers a
  `PushPublisher<T>` as one more `IPublisher<T>` beside the in-process one; it sends the
  message's name (`PushedMessage<T>.Key`, the full type name — the one rule both ends read) and
  its body in `JsonOptions.Wire` to this scope's `PushAudience`, on every road at once. The
  client end registers a `PushedMessage<T>` per message, and the feed publishes only what that
  closed list names — the server's word picks an entry, never which type a string becomes, and
  nothing is reflected at runtime.
- **Two transports, and the client picks.** Both are mapped always, so the server cannot know
  which one a seat chose: SignalR at `PushFeed.Path` and Server-Sent Events at
  `PushFeed.SsePath`. A Wasm host picks by which transport project it references and calls that
  project's `services.AddPush(origin)` in its own `Program.cs` — `HubFeed`
  (`NSail.Messaging.SignalR`) or `SseFeed` (`NSail.Messaging.Sse`), which carries no vendor
  client into the download. `NSail.BaseServices.Wasm` references neither, because a transport
  referenced there — declared or transitive — is one every client pays for whether it opens a
  feed or not; `WasmDownloadClosureTests` is what keeps it out (baseservices.md, Wasm
  bootstrap). What the two
  feeds owe equally is one rule and not one per transport: the closed-list dispatch and the
  logged listener failure (`PushDispatch`) and the retry ladder (`PushRetry`), both
  `NSail.Messaging.Runtime`. The push only ever flows server → browser, which is why SSE
  carries all of it.
- **A push leaves after the commit.** Published inside an operation, it is registered on the
  scope's `AfterCommit` (`RegisterOrRun`): a client re-reads the moment it hears, on a
  connection that sees only what committed, and an operation that rolls back pushes nothing.
  Outside an operation (a background job, a hosted service) it leaves at once. A producer wraps
  nothing.
- **Not exclusive with anything.** Publish is broadcast: the event still reaches every
  server-side `IHandler` and subscription in-process, and the push is one more audience.
  `[Pushed]` says nothing about `Send`; a message that is sent is a command, not something
  that happened.
- **The audience is the tenant, so a pushed event carries no row and no words.** Every seat
  of the tenant hears it whatever its branch. It says that something moved; the listener
  re-reads through its own org-scoped read and decides. Channels' `ConversationsMoved` is the
  shape: empty, answered by `ConversationWatch` asking the seat's own stamp (the product's inventory-kits page,
  Channels). The generator holds the rule: a `[Pushed]` event with a public property is
  `NSG003`, and `[Pushed]` on a type that is not an `IMessage` is `NSG002` — build errors,
  never a silent skip (generation.md, Diagnostics).
- **The wall is the edge's.** Both doors are `NSail.Messaging.WebApi`'s, mapped by
  `UseBaseWebApi` under `api/` so an anonymous connect is a 401 and not a redirect to a
  sign-in page a feed cannot follow: `PushHub` (`[Authorize]`) joins each connection to its
  scope's `PushAudience`, and the event-stream endpoint (`RequireAuthorization`) holds its line
  in the audience its own request resolved — a stream IS its request. The answer is asked again
  while the line is held: `PushAudience.Watch()` is the seam, and the hub and the stream end the
  connection once it says the right to listen is gone (`TenantPushAudience`: the tenant is
  suspended, within `Tenancy:StateCacheSeconds` plus the second it polls at). A publish reaches the same audience on both. The Stack's
  messaging knows no tenant, so the audience is a seam: the install's one by default, the
  tenant's under `AddBaseWebApi` (`TenantPushAudience`) — the tenant `TenancyMiddleware`
  resolved for the request, after `TenantClaimMiddleware` refused a ticket minted for another.
  A client says nothing on either door; it only listens.
- **Nothing is replayed.** What was pushed before a line was up — before the first connect
  or during a drop — is gone, and the feed publishes `PushConnected` every time the line comes
  up. A listener that keeps a screen current through a pushed event asks again on it: the
  catch-up is its own read. The feed retries forever on a fixed ladder (`PushRetry`) — the first
  connect, a drop, and a line the server closed cleanly (a deploy stopping, an aborted
  connection), which SignalR's own reconnect leaves closed (`PushTests`, the drop) — except when
  the server refuses the session (401/403: a cookie that expired, a ticket for another tenant):
  then it stops, and the sign-in that follows reloads the app and opens a feed of its own. The
  ladder starts over only for a line that stayed up `PushRetry.Steady`, however it ended, on
  either transport; one that closed sooner — a 200 and a hang-up — climbs on, so a server
  answering and ending the body is not met with a connect and a catch-up per cycle, at the
  price of a catch-up up to the last step late. A
  line that falls so far behind that its queue fills is dropped rather than held, for the same
  reason: the reconnect is the catch-up. A listener that throws on a pushed event or on
  `PushConnected` is logged, never swallowed.
- **The chrome opens it.** `NsSetup` calls `PushFeed.Open()` for a signed-in session and
  `Close()` on sign-out, because it is the one root every page renders under, in the scope the
  screens subscribe in. A host with no transport composes the closed `PushFeed`
  (`AddMessaging`), which is what the server prerender gets.
- **Publish after the work is done, outside an operation.** With no operation the push leaves at
  once and is fast enough to beat a sibling handler of the same publish, so an event that tells
  clients to re-read is published after the event the re-read depends on returns
  (`DbChannelJournal.Moved`: Tickets' routing files the arrival, then the clients are told).
  Inside an operation there is nothing to order: the push leaves after the commit.
- **One process.** A group and an open stream alike live in the process that holds the
  connection. A second replica of a product host needs a backplane — SignalR's for the hub, and
  for the streams something that carries a publish between processes — before it ships.

---

## Headers, and the delivery's own context

An operation sometimes has to say something ABOUT itself that is not part of what it means —
which control asked for it, one day which request it came in on. That is a header (a
correlation id), never a field on the message: `PartySaved` keeps its shape, and
`IHandler`/`SubscriptionDelegate` keep their signatures.

```csharp
await mediator.Publish(new PartySaved { Id = id }, headers);   // write side: the call itself
...
var asker = _deliveries.Context?.GetHeader(MessageHeaders.Source);   // read side: injected
```

- **The write side is the argument, and only the argument.** `Send` and `Publish` take an
  optional `IReadOnlyDictionary<string, string>` before the token. There is deliberately **no
  ambient write API** (no `mediator.Context.Headers.Add(...)`): that is temporal and
  call-order coupling, and a caller would use it like `HttpClient.DefaultRequestHeaders` and
  leak a token onto the next operation.
- **The read side is `MessageContextAccessor`, injected** — the `IHttpContextAccessor` pattern.
  The pipelines open a `MessageContext` around the delivery; every interceptor, rule, handler
  and subscriber of THAT operation reads it; it is gone when the operation returns. Null when
  the call carried no headers.
- **A delivery's context is assigned, never inherited.** An event published from inside another
  delivery is its own operation and starts clean.
- **Values are strings**, so they cross HTTP with no invented serialization; names match
  case-insensitively, as HTTP's do.
- **Nothing but the Stack writes the ambient.** `AsyncLocal` is only the accessor's
  implementation. A test injects a `MessageContextAccessor` subclass and needs no flow.
- **The UI fills one header for free.** `NsPartial.Publish` adds `MessageHeaders.Source` from
  the component's own `Source`, which `NsPage` reads off its query. What that buys a lookup:
  [ui/fields.md](ui/fields.md).

### The same context after a transport hop

**A delivery says the same thing whichever transport carried it.** A send crossing HTTP
carries its headers as **`X-NSail-{name}`**, and the far side reads them through the same
injected accessor:

- **One prefix, owned once.** `WireHeaders` (`NSail.Messaging.Runtime.Context`) holds the
  prefix and both conversions. The logical name survives: the far side reads `source`, not
  `X-NSail-source`.
- **The sender stamps.** `HttpSender.WithContext` reads `MessageContextAccessor` and stamps
  what the open delivery carries — `SendPipeline` opens the context around everything and a
  transport sender owns no scope, so the sender runs inside it. **`ISender`'s signature says
  nothing about the wire**; the generated sender gained one constructor parameter.
- **The endpoint extracts.** The generated entry binds the `HttpContext` and calls
  `DeliveryHeaders.Read` (`NSail.Messaging.WebApi`). A request with no `X-NSail-*` header
  answers **null, not an empty context**, like a headerless in-process send.
- **Loose first, deliberately: there is no allowlist.** Every `X-NSail-*` header on the
  request becomes a delivery header.
- **Reserved names (not an allowlist).** `X-NSail-Tenant` is the transport's own word — the
  proxy strips the incoming copy and writes its own ([data-tenancy.md](data-tenancy.md#caddy-assigns-the-tenant-postgres-is-the-registry)) — so a delivery
  neither stamps it nor arrives carrying it; otherwise a header named `Tenant` would shadow
  the install's tenancy answer. `TenantHeaderReservationTests`
  (`NSail.BaseServices.WebApi.Tests`) holds the two declarations equal. `X-NSail-Version` is
  the second (below).

**The deferred tightening (an open task).** *An allowlist of accepted header names becomes
mandatory before any public or multi-tenant surface consumes a header.* Today any caller of a
generated endpoint can set any `X-NSail-*` name and value, so **a header is caller input**: a
handler may correlate with one, and must never authorize, identify or scope by one. The
tightening owes: the set of names an install accepts (and where a kit declares its own), a
ceiling on count and value length, and what a refused name does (dropped silently or
answered). The stamp, `HttpSender.WithContext`, uses `TryAddWithoutValidation` — which is
what lets an arbitrary NAME cross — and does not validate values.

Proof: `DeliveryHeadersCrossTheWireTests` (`NSail.Messaging.WebApi.Tests`) runs the real
generated sender and endpoint over one real request; the halves are pinned in
`NSail.Messaging.Http.Tests` and `NSail.SourceGenerator.Tests`.

### The answer says which build gave it

**Every response to a signed-in caller carries `X-NSail-Version`**, the server's build
(`BuildVersionMiddleware`, baseservices.md; an anonymous answer, or one given before
authentication runs, carries none), and the client compares it against the build it booted with. Otherwise a
tab opened before a release keeps calling the new API with old generated senders until a
value that build cannot read arrives (an enum member added since, travelling as a string) and
dies in the browser over a 200.

- **The read is under the client, not inside the sender.** `ServerBuildHandler` is a
  `DelegatingHandler` added to **every** named client through
  `ConfigureAll<HttpClientFactoryOptions>` (like the default base address), so an
  unconfigured name is covered, and so is the **non-2xx** path, which leaves `HttpSender`
  through `HandleError` without returning a response.
- **The comparison is one rule in one place**, `ServerBuild.Answered` (`NSail.Builds`,
  types.md): a missing header, a blank one, and this process's own build are all silence, and
  so is the same version under another `+revision` — build metadata is ignored when versions
  are compared (SemVer 2.0, 10), while a different version, an older one included, still moves.
  **A response a cache can replay is not read at all** (`Cache-Control` with `max-age` above
  zero, or `immutable`): a browser hands it back with the build word of the day it was
  stored, so an `immutable` image fetched before a deploy told every later boot that the server
  had moved. Responses that must be revalidated, and the API's own, are answered live and are
  read. **Nothing stamps a version outside the container build** (`deploy/Dockerfile` passes
  `InformationalVersion` to the whole publish, client assembly included), so at a developer's
  desk both halves read the same default and compare equal.
- **It fires once, and offers**: the chrome above every page raises a non-blocking bar and
  the operator picks the moment (`NsSetup`, intentional-ui.md). Nothing reloads by itself — a
  forced reload mid-form loses what was typed.
- **`X-NSail-Version` is the second reserved name**: the transport speaks it on the way back,
  so a delivery may not speak it on the way out.

---

## Naming

Messages are short, explicit, intention-driven — they read like actions or events, not
technical constructs. Good: `CreatePrescription`, `SignIn`. Bad:
`PrescriptionServiceRequest`, `ProcessPrescriptionMessage`.

---

## Handlers

Small and focused: one action, one responsibility. Multiple message types can share one
handler class:

```csharp
[Injectable]
public class PrescriptionHandler :
    IHandler<CreatePrescription>,
    IHandler<GetPrescription, Prescription>
{
    // ...
}
```

Avoid large multi-purpose handlers and hidden side effects.

**A handler that reads or writes an org-scoped entity owes nsail's `plugins/nsail-kits/doctrine/org-map.md` a row** (Messages — where
each send stands), and so does the `IValidator<T>` beside it: whether the message names a branch
or consolidates over the seat's, what protects a row it names by id, and what a write that can
move the row between branches puts to the policy. `OrgAxisMessageTests` fails on a message with
no row, so a new send is classified in the same PR that founds it.

---

## Errors

Server handlers throw `BusinessException` (from `NSail.Problems`) for expected failures; the
HTTP layer serializes them as RFC 7807-style `Problem` responses ([types.md](types.md)).

**A Problem the user reads names what the user typed, never an internal id.** `AlreadyExists`
gets the conflicting VALUE the caller supplied — the name, the code, the tax id — never the
raw Guid. Some older call sites still pass the raw id: check the argument, not the
surrounding style, when you touch one. A unique key a form binds is refused with
`AlreadyExists<TMessage>(m => m.Sku, value)`: the issue anchors to that member, so the form
draws it under the field the person typed (`Problems.AlreadyExistsAt`); the entity overloads
are for a refusal no field carries.

---

## Validators

A composing app refuses a kit operation that breaks the app's rules by registering an
`IValidator<TMessage>` (`NSail.Messaging.Runtime.Validation`). **The mechanism is the
Stack's, the rule is the app's**: the kit keeps its contract, and the app that knows more
about the article gets to say no.

```csharp
[Injectable(As = [typeof(IValidator<UpdateProduct>)])]
public class ProductTypeValidator : IValidator<UpdateProduct>
{
    public async Task<Problem?> Validate(UpdateProduct message, CancellationToken cancellationToken)
    {
        // the Problem that refuses the send, or null to allow it
    }
}
```

`MessageValidator` (the message's own DataAnnotations — what the *message* declares about
itself) and `IValidator` (what a *module downstream* declares about the message) are
different jobs. Both run structurally after every interceptor — DataAnnotations first, then
business rules.

- **An undefined enum number is refused with no attribute.** The wire reads enum numbers, so
  `MessageValidator` also refuses a member (or each element of a collection, `Kinds[1]`)
  holding a number no enum member defines — `OutOfRange` on the field; a `[Flags]` enum by its
  mask. Consequence: a non-nullable enum without a zero member that a message leaves unchosen
  is refused — declare the zero member or make the field nullable (mapped onto a non-nullable
  entity member, a nullable field is NSG025: see the Mapping section of [data.md](data.md)).
- **Refusal speaks `Problem`.** The pipeline turns a returned `Problem` into the same
  `BusinessException` a handler throws; nothing new travels on the wire.
- **Order is structural, not registration order.** `SendPipeline` runs DataAnnotations and
  every `IValidator<TMessage>` innermost — after every `IInterceptor`, before the sender. So
  no validation is reachable ahead of the security gate whatever the host or composition: an
  unauthorized caller meets `Forbidden`, never `InvalidModel` or `Invalid`, and never makes a
  rule spend a query. `SendPipeline` calls `MessageValidator.Guard` directly rather than
  resolving it from the interceptor bag, so no composition can land validation elsewhere.
- **One contract, either arity.** `IValidator<TMessage>` is keyed on the message alone — a
  save-time rule has nothing to say about what the operation returns.
- **First refusal wins** and short-circuits: a `Problem` carries one code and one title.
- **Register a rule where its data lives.** A validator that reads the database belongs to
  the host that owns it, never to a client; the client's own refusals are the message's
  DataAnnotations, which `SendPipeline` checks unconditionally on both sides.
- **An attribute may name its own problem code.** `MessageValidator` maps the BCL vocabulary
  (`Required`, `Mismatch`, `MaxLength`, `Range`, the format family) and answers the generic
  `Invalid` for everything else. A `ValidationAttribute` implementing `ICodedValidation`
  (`NSail.Messaging.Runtime.Validation`) supplies its own code, so its rows are
  `Problems.{Code}` in the owning module's catalog — and `Problems.{Code}.{field}` where one
  rule answers differently per field (the ladder `StringManager` takes for any Issue). That
  scoped rung is also how a field earns its own sentence with no attribute of its own:
  `Problems.InvalidFormat.AreaCode` (Directory) is a plain `[RegularExpression]` saying the rule
  in the screen's words.
  **The screen reads the same code off the same attribute, through the same switch**:
  `RefusalWords` hands the failing attribute to `MessageValidator.IssueFor` rather than keeping
  a vocabulary of its own, so the sentence under the field and a server refusal are one string
  in one file and neither end can gain a code the other does not say.
  - **A rule that decides its case off another member names it on the result it returns**: a
    `CodedValidationResult` (code, message, arguments) is read before the attribute's own
    `Code` and `Arguments`, at both ends — `RefusalWords` hands `IssueFor` the result along with
    the attribute. The attribute instance is cached per type (`MessageValidator`'s plan, the
    BCL's own reflection), so a case can live only on the result: one `[TaxId]` refusing a
    Uruguayan party's RUC and an Argentine one's neutral sentence returns the first coded and
    the second plain. A result without a code is worded by the attribute's, so the attribute
    stays `ICodedValidation` for the rows a sweep reads off it; every code a result can mint has
    its row too, which no sweep reads, so its test owes it.
  - The Stack ships the mechanism and the domain-free attributes: `[NotFuture]` (calendar
    bound over `BusinessDate.Today`); `[NotNegative]` (floor at zero; zero passes);
    `[PositiveAmount]` (refuses zero, a negative, and a fraction under a cent);
    `[NotAbove(nameof(Other))]` (a "desde" held under its "hasta"; equal passes, and so does
    a pair with only one end); `[Color]` (a hex, `rgb()`/`rgba()` or a bare keyword, as
    `InvalidFormat` — the rule `NsColorText` paints by, so no stored color is one a style
    drops). A rule about a country's tax id belongs to the kit owning the
    field (`[Cuit]`, Directory).
  - **The numbers its sentence names travel with it**: `Arguments` ({`from`}, {`to`}) fills
    the catalog's tokens from the same bound the attribute refuses by, so moving a bound
    needs no second edit. Every problem argument is culture-neutral (invariant numbers, ISO
    8601 dates and instants). The client localizes three by name — `entity` (a concept key),
    `at` (an instant, on the reader's clock in `RegionCulture.ForMoments`' shape —
    [localization.md](ui/localization.md)) and `dates` (one ISO date or several joined by
    `", "`, in the date field's padded short date); an invariant decimal (`-30.00`, `0.25`) in
    any argument but `value` and `id` (identifiers keep what was typed) takes the reader's decimal separator, and every other argument
    reaches the sentence as the wire carries it, so name an instant `at`, calendar dates
    `dates`, and send integers and decimals as invariant numbers.
  - **Every declared code has its sentence in every language**: `CodedValidationStringTests`
    (`NSail.Architecture.Tests`, enforced in the products' repository) sweeps the tree's declarations, not its attribute types — a
    code may be derived from the attribute's argument. The Stack's own copy,
    `test/Stack/Messaging/NSail.Messaging.Declarations.Tests/CodedValidationStringTests.cs`, checks the codes
    the Stack mints (its coded attributes and the BCL vocabulary) against the shared catalogs' two languages.
- **A rule a HANDLER owns names a code the same way.** `InputProblemBuilder.AddInvalid(code,
  field, message, arguments)` is the shape; the two-argument sibling puts every rule on one
  field under the shared `Invalid` code, so none of them can be worded or placed apart (the
  screen draws "Valor inválido" and names the reason nowhere). The same sweep counts these sites, so a
  minted code with no row fails the build, and a file half converted is the thing to avoid —
  the claim worth being able to make is that no bare `AddInvalid(field, message)` is left in it.
- **A rule may be about two members, and it reads the second off the model.**
  `MessageValidator` calls `GetValidationResult` with a `ValidationContext` built on the
  model, never the `IsValid(value)` overload, so a cross-field attribute refuses on the wire
  exactly as on the screen. The refusal is drawn under the member carrying the attribute, so
  a pair declares its order on one end only.
- **A rule composed at run time is read as a service, off the context.** Every context the walk
  builds carries the service provider of the operation carrying the message — the scope
  `IAmbientSender.Run` hands `SendPipeline`, or the pipeline's own — so an attribute or an
  `IValidatableObject` calls `validationContext.GetService` for a rule a kit registers (a
  document's format by its country) instead of keeping it in the core or in a static. The
  pipeline validates on both sides, so on a WebAssembly client a server-only service is absent:
  the attribute answers what it decides with nothing to ask, and the server's pass is the one
  that refuses. `MessageValidator.Validate(message)` with no provider hands a context whose
  `GetService` answers null.
- **A nested model is walked only where a member opens it.** `MessageValidator` reads the
  message's own members; `[Validated]` (`NSail.Messaging.Runtime.Validation`) walks into the
  member's model, naming the field by its path (`Right.Sphere`) — which `NsForm` resolves to
  find the input. Opt-in per member on purpose: a row model (a sale line, a channel) is
  enforced by neither end until something says so, and the screen keeps the same scope
  (`ui/fields.md`). Optical's `CreatePrescription.Right`/`Left` are the precedent.
  **A `[Validated]` collection (`List<T>`, `IEnumerable<T>`, an array) is walked element by
  element** rather than as one model — a `List<T>`'s own properties (`Count`, `Capacity`) are
  not the member anybody meant — and each element's path names its position
  (`Addresses[1].Street`), the same shape `NsForm` already resolves for a nested model's own
  path. The walk recurses: an element carrying its own `[Validated]` member opens it exactly as
  a message's own member would. A member the attribute does not mark is walked by nobody,
  collection or not — the rows of a `[Composition]` a message does not open with `[Validated]`
  are enforced by neither end, same as a lone nested model today.
- **A number or a code declares its bound, or says on the record that it has none.**
  `DeclaredBoundTests` (the products' `NSail.Architecture.Tests`, enforced in the products'
  repository; the Stack's own messages in
  `test/Stack/Messaging/NSail.Messaging.Declarations.Tests/DeclaredBoundTests.cs`,
  which checks bounds and walks `[Validated]` element types but keeps no identifier-format list) walks exactly `MessageValidator`'s reach —
  every shipped `IMessage` plus any model opened with `[Validated]`, into a collection's
  ELEMENT type rather than the collection itself — and fails the build when
  a numeric or `string` member declares nothing. A number wants a range (`[Range]` **or a
  subclass**, `[NotNegative]`, `[NotAbove]`; a floor alone counts). A string wants a length
  or a format. A string whose name reads as an identifier (`*Cae`, `*Code`, `*Cuit`, `*TaxId`
  — the list lives in the test) must have a FORMAT: a CAE under `[MaxLength(14)]` still takes
  "abc". The opt-out is `[Unbounded("<why>")]` (`NSail.Messaging.Annotations`, in scope in
  every `.Sdk`); it has no runtime behaviour, and **the reason is the record** — required by
  the constructor, a blank one refused. It covers both honest cases: the domain names no
  bound (`uint Version` is a concurrency token, not a quantity), or the bound depends on a
  value the message does not carry and an `IValidator` owns it
  (`AuthorizeWorkOrder.CoveredAmount` runs from zero to the order's own total). Answering the
  gate is a decision, never a number picked to reach green (testing.md, ruling 11). Out of
  scope, deliberately: dates, `TimeSpan`, `Guid`, `bool`, enums and the collection MEMBER
  itself (its own shape has no bound to declare — its opened element's members still answer
  to the gate like any other) — dates are ~75 distinct decisions (a birth date is not a
  booking date) and are the widening testing.md ruling 3's shrinking exemption list is for.
- **A bound is declared once where it repeats.** `PagedMessage` (`NSail.Paging`) carries
  `PageIndex`/`PageSize` for the 37 list messages, and `[SearchTerm]`
  (`NSail.Messaging.Runtime.Validation`, a `MaxLength` subclass) caps a typed search term for
  the 57 that have one. `PageSize = 0` still means "the caller did not choose" (the handler's
  clamp answers it), so the declaration refuses only what no caller sends.

### The gate answers before model binding too

The pipeline starts only after ASP.NET has bound every parameter of the generated endpoint,
so anything refused during binding — a `[FromBody]` DTO with no body, an omitted `required`
query member — would answer `400 InvalidModel` ahead of the security gate. So the gate is
answered one layer further out by `EndpointGateMiddleware` (`NSail.BaseServices.WebApi`),
which `UseBaseWebApi` runs after authentication and ahead of `MapEndpoints`:

- **It reads the message off the route, not the request.** Every generated entry carries
  `MessageEndpointMetadata` (`.WithMetadata(...)` in the entry template), so the matched
  endpoint names its message type before the body is read.
- **It asks `SecurityManager.PreRefusal`, never `Authorize`** — there is no message yet to read
  field constraints from. Its policy half is `PreAuthorize`, which ignores fields and so can
  only be *more* permissive than `SecurityInterceptor`: a refusal there means no policy applies
  to that key for that session at all, which `Authorize` would refuse whatever the values.
- **Which refusal it is comes from the manager, not from here.** A message whose
  `[RequiresFeature]` key the install's entitlements bag closes is answered
  `FeatureUnavailable`, not the permission refusal — at this door exactly as at the interceptor
  behind it, because `PreRefusal` reads the bag awaited the way `Authorize` does
  (permissions.md).
- **`SecurityInterceptor` is still the real guard**, unchanged. This one denies sooner; it
  never allows.
- **Opt-in like the interceptor.** `AddSecurityEnforcement` registers the
  `SecurityEnforcement` marker; without it the middleware no-ops, so a client or Wasm host
  stays permissive and lets the server say 403.
- **Enforcement over the permissive providers does not start.** `AddSecurityEnforcement` adds a
  startup check: `RelationProvider` and `CredentialProvider` must have been replaced (Iam does),
  or the host says `AcceptPermissiveProviders()`. `AddSecurity()` alone stays permissive.

An authorized caller notices nothing: binding runs as before, and a malformed request gets
the same `400`/`422`.

Known and deliberate: a wrong `Content-Type` still answers **415** ahead of everything — the
router's content-type matcher decides during endpoint *selection*, before any endpoint or
metadata exists to gate on. It is transport negotiation: it names no field, spends no query,
and answers every caller identically.

`EndpointGateTests` (the products' `NSail.Architecture.Tests`, enforced in the products' repository;
the Sample's endpoints in `test/Stack/BaseServices/NSail.BaseServices.WebApi.Tests/EndpointGateTests.cs`) pins the contract: every generated endpoint,
probed anonymously with no body and no content type, must answer the gate's denial. It runs
against a host whose only policies are the Stack's own audience-less built-ins (`AddTelemetry`'s):
the test derives from those policies which doors must pass the gate and every other endpoint must
deny, so the sweep is total, with no anonymous-exception list to maintain.

### A public door declares its ceiling, and the message is where

**`[Throttled(perMinute)]`** (`NSail.Messaging.Annotations`) caps how often one caller may send
a message over HTTP. `ThrottleMiddleware` (`NSail.BaseServices.WebApi`) reads it off the same
`MessageEndpointMetadata` the gate reads and partitions .NET's fixed-window limiter per
**message and caller**, the caller being `Connection.RemoteIpAddress` (already rewritten by
`UseForwardedHeaders` where the install runs behind a proxy) — an IPv4 address, or the /64 of
an IPv6 one, because a client owns its whole /64 and a full-address key would hand it a fresh
budget per request. Forwarded headers are believed only from `Security:TrustedProxies`. Refusal is a `Problem`,
`SecurityProblem.TooManyRequests` — 429, code `TooManyRequests` — so a client never has to
recognise a refusal by status number alone.

- **A door that guesses a secret also caps the account.** `[Throttled(perMinute, Identity = nameof(SignIn.Login), IdentityPerMinute = n)]`
  names the property that identifies the account (sign-in's login, a code request's address);
  `nameof` because NSG016 refuses a name that matches no readable property, and a bare literal would
  silence the cap after a rename. After the per-address window admits the send, the middleware
  reads the identity before binding and chains a second fixed window per message, tenant and
  identity, from every address together (case and spaces folded, length bounded). The tenant is
  part of the key because an account name is a tenant's own: a common one (`qa`, `helpdesk`)
  spent on one tenant must not lock the same name out of every tenant on the cell. The per-address ceiling
  stays, so a shared address is not penalized beyond it; a per-address ceiling alone is never met
  by a botnet or an IPv6 /64 rotating against one known account.
- **The identity is a member of the JSON body.** The generated endpoint binds a body message's
  members from the body, so that is the one place the cap and the handler agree on; NSG016
  refuses an `Identity` that is a route, query or header member, that is not a `string`, or that
  carries `[JsonPropertyName]`: the middleware reads the string under the property's own name,
  so a number or a renamed wire name would leave every send in the shared partition. Where a name repeats in the body the last occurrence wins, as it
  does when the binder assigns the members, so the sender cannot pick a partition apart from
  the value the handler sees. A send whose identity cannot be read — a body past 16 KB, not
  JSON, not UTF-8, or without the property — is counted in one shared partition rather than
  exempted, so padding or omitting the field is no way out of the cap; the binder then answers
  a broken body 400 `InvalidModel`. The body is buffered in memory only,
  within that bound.
- **The cap has a price**: a stranger can spend a known account's budget and leave its owner on
  429 from their own address for the rest of the minute. That is the trade for bounding guesses
  against one account; set `IdentityPerMinute` with it in mind.
- **The declaration rides the message, never a path**: the route is derived from the
  message, so a path-based declaration could only name an address that had moved.
- **It stands in FRONT of the gate.** Volume is not a permission question; a flood is refused
  before any policy evaluation.
- **Who declares one**: a message whose endpoint is reachable by somebody the install never
  authenticated — a door opened by a token in a URL (`Channels.Replies.*`), a webhook. A
  message behind a policy is already bounded by who holds the grant; a ceiling there would
  only refuse a customer mid-work. The ceiling is per message, not shared, so a flood on one
  public door cannot close the others.
- **The one exception is the tenant's request budget**, and it is not a `[Throttled]`: it
  counts every authenticated send of a tenant, whatever the message, against the figure the
  product sells (`RequestBudgetMiddleware`, baseservices.md). It refuses behind a policy because
  it is a rate: the work it refuses is deferred rather than lost, and without it one tenant's
  flood is spent out of every other tenant's share of the install
  ([data-tenancy.md](data-tenancy.md#the-installs-own-record-of-a-tenant-its-state-its-plan-what-the-plan-includes-and-what-it-is-born-with)).
  An anonymous send never counts against it, so a public door spends only its own ceiling.
- **An in-process `Send` spends nothing.** The middleware reads the attribute of the message
  the *request* names, so a door that relays a message somebody else chose — the Assistant's
  confirm (the product's assistant page) — would carry a metered one past its own ceiling. Such a door refuses
  the metered messages instead of relaying them; the exclusion is read off the attribute, never
  listed.
- **Write the number for the worse reading of "one caller".** An install that does not set
  `ASPNETCORE_FORWARDEDHEADERS_ENABLED` sees the proxy's address for everybody, so the ceiling
  must hold for a whole shop; an install that turns the header on and names its proxies in
  `Security:TrustedProxies` gets the per-person reading. On a token door a ceiling limits the cost of being hammered, not guessing — 32
  bytes of entropy makes guessing infeasible at any rate.

Proof: `ThrottleTests` (`NSail.BaseServices.WebApi.Tests`), through `AddBaseWebApi`/
`UseBaseWebApi` as a product calls them.

---

## Anti-patterns

- multiple handlers for a single `Send`
- using messaging for every method call, or replacing a simple private method call with a message
- over-abstracting simple logic
- tightly coupling handlers to infrastructure details
