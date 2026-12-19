using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Fulow.Ai;
using Fulow.Application.Dtos.AiAssistantDtos;
using Fulow.Application.Features.Ai;
using Fulow.Application.Features.Ai.Assistant;
using Fulow.Application.Features.Ai.Connections;
using Fulow.Application.Interfaces;
using Fulow.Application.Interfaces.Ai;
using Fulow.Application.Interfaces.Secrets;
using Fulow.Domain;
using Fulow.Infrastructure.Persistence.Context;
using Milvasoft.Core.Abstractions;
using Milvasoft.Fulow.Sdk.Utils;
using System.Diagnostics;
using System.Globalization;
using System.Runtime.CompilerServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Threading.Channels;
using AiToolCall = Fulow.Domain.AiToolCall;

namespace Fulow.Infrastructure.Services.Ai;

/// <inheritdoc cref="IAssistantService"/>
public class AssistantService(IServiceScopeFactory scopeFactory,
                              IProjectContext projectContext,
                              IAssistantTools tools,
                              IAssistantMemory memory,
                              AssistantSubjectSource subjects,
                              IAiConnectionClient client,
                              ProjectSecretMasking masking,
                              IOptions<AssistantOptions> options,
                              IHttpContextAccessor httpContextAccessor,
                              ILoggerFactory loggerFactory) : IAssistantService
{
    // A request holds its conversation for this long and renews that. A server that is gone does not.
    private const int _holdSeconds = 15;
    private static readonly TimeSpan _renewInterval = TimeSpan.FromSeconds(5);

    // The work running on this server, per conversation, so a stop reaches it at once.
    private static readonly System.Collections.Concurrent.ConcurrentDictionary<Guid, CancellationTokenSource> _running = new();

    private readonly AssistantOptions _options = options.Value;
    private readonly IMilvaLogger _logger = loggerFactory.CreateMilvaLogger<AssistantService>();
    // Read when a request starts work: which workflows are tools can change.
    private Dictionary<string, AssistantTool> _tools = [];

    private string UserName => httpContextAccessor.HttpContext?.User?.Identity?.Name;

    /// <inheritdoc/>
    public async Task<List<AssistantConversationDto>> ListAsync(int userId, CancellationToken cancellationToken = default)
    {
        await using var scope = scopeFactory.CreateAsyncScope();

        return await Conversations(Db(scope), userId).OrderByDescending(c => c.UpdatedAt)
                                                     .Take(100)
                                                     .Select(c => new AssistantConversationDto { Id = c.Id, Title = c.Title, UpdatedAt = c.UpdatedAt, Busy = c.BusyUntil != null && c.BusyUntil > DateTime.UtcNow })
                                                     .ToListAsync(cancellationToken);
    }

    /// <inheritdoc/>
    public async Task<AssistantConversationDetailDto> GetAsync(int userId, Guid conversationId, CancellationToken cancellationToken = default)
    {
        await using var scope = scopeFactory.CreateAsyncScope();

        var db = Db(scope);
        var conversation = await Conversations(db, userId).FirstOrDefaultAsync(c => c.Id == conversationId, cancellationToken);

        if (conversation == null)
            return null;

        var messages = await db.AiConversationMessages.AsNoTracking().Where(m => m.ConversationId == conversationId).OrderBy(m => m.Sequence).ToListAsync(cancellationToken);
        var calls = (await db.AiToolCalls.AsNoTracking().Where(c => c.ConversationId == conversationId).OrderBy(c => c.Position).ToListAsync(cancellationToken)).ToLookup(c => c.MessageId);
        var files = (await db.AiConversationAttachments.AsNoTracking()
                             .Where(a => a.ConversationId == conversationId)
                             .OrderBy(a => a.Position)
                             .Select(a => new { a.MessageId, Dto = new AssistantAttachmentDto { Id = a.Id, Name = a.Name, MediaType = a.MediaType, Size = a.Size } })
                             .ToListAsync(cancellationToken)).ToLookup(a => a.MessageId, a => a.Dto);

        return new AssistantConversationDetailDto
        {
            Id = conversation.Id,
            Title = conversation.Title,
            UpdatedAt = conversation.UpdatedAt,
            Busy = conversation.BusyUntil != null && conversation.BusyUntil > DateTime.UtcNow,
            Messages = [.. messages.Where(m => m.Role is AiConversationRole.User or AiConversationRole.Assistant && !IsEmpty(m, calls)).Select(m => new AssistantMessageDto { Role = m.Role, Text = m.Text, ToolCalls = [.. calls[m.Id].Select(ToDto)], Attachments = [.. files[m.Id]] })]
        };
    }

    /// <inheritdoc/>
    public async Task<AiConversationAttachment> GetAttachmentAsync(int userId, Guid conversationId, Guid attachmentId, CancellationToken cancellationToken = default)
    {
        await using var scope = scopeFactory.CreateAsyncScope();

        var db = Db(scope);

        if (!await Conversations(db, userId).AnyAsync(c => c.Id == conversationId, cancellationToken))
            return null;

        return await db.AiConversationAttachments.AsNoTracking().FirstOrDefaultAsync(a => a.Id == attachmentId && a.ConversationId == conversationId, cancellationToken);
    }

    /// <inheritdoc/>
    public async Task<bool> DeleteAsync(int userId, Guid conversationId, CancellationToken cancellationToken = default)
    {
        await using var scope = scopeFactory.CreateAsyncScope();

        return await Conversations(Db(scope), userId).Where(c => c.Id == conversationId).ExecuteDeleteAsync(cancellationToken) > 0;
    }

    /// <inheritdoc/>
    public async Task<bool> StopAsync(int userId, Guid conversationId, CancellationToken cancellationToken = default)
    {
        await using var scope = scopeFactory.CreateAsyncScope();

        var db = Db(scope);

        if (!await Conversations(db, userId).AnyAsync(c => c.Id == conversationId, cancellationToken))
            return false;

        if (_running.TryGetValue(conversationId, out var stop))
        {
            await stop.CancelAsync();

            return true;
        }

        // Another server works on it, or the work ended without letting go: releasing the conversation stops that server at its next renewal.
        await db.AiConversations.Where(c => c.Id == conversationId)
                                .ExecuteUpdateAsync(s => s.SetProperty(c => c.BusyUntil, (DateTime?)null).SetProperty(c => c.BusyBy, (Guid?)null), cancellationToken);

        return true;
    }

    /// <inheritdoc/>
    public IAsyncEnumerable<AssistantEventDto> SendAsync(int userId, AssistantMessageRequest request, CancellationToken cancellationToken = default)
        => RunAsync((run, token) => SendCoreAsync(run, userId, request, token), cancellationToken);

    /// <inheritdoc/>
    public IAsyncEnumerable<AssistantEventDto> DecideAsync(int userId, AssistantDecisionRequest request, CancellationToken cancellationToken = default)
        => RunAsync((run, token) => DecideCoreAsync(run, userId, request, token), cancellationToken);

    private async Task SendCoreAsync(Run run, int userId, AssistantMessageRequest request, CancellationToken cancellationToken)
    {
        var text = request.Text?.Trim() ?? string.Empty;
        var (files, fileProblem) = AssistantAttachments.Read(request.Attachments);

        if (fileProblem != null)
            throw new AssistantException(fileProblem);

        if (text.Length == 0 && files.Count == 0 && request.Subject == null)
            throw new AssistantException("Write a message.");

        if (text.Length > _options.MaxMessageLength)
            throw new AssistantException($"The message may be at most {_options.MaxMessageLength} characters.");

        run.Connection = await GetConnectionAsync(run, request.ConnectionId, cancellationToken);
        run.QuickConnection = await QuickConnectionAsync(run, cancellationToken);
        run.Page = AssistantPrompt.CleanPage(request.Page);
        run.Approval = AssistantApproval.Normalize(request.Approval);

        if (AssistantEditor.Problem(request.Editor) is { } problem)
            throw new AssistantException(problem);

        run.EditorKind = AssistantEditor.Kind(request.Editor?.Kind);

        // The editor's content comes when it changed; the model keeps the last one it was given.
        var editor = request.Editor?.Content == null ? null : AssistantEditor.Block(request.Editor);

        // A secret pasted by the user goes no further than the ones in tool results.
        await masking.LearnAsync(projectContext.ProjectId, text, cancellationToken);
        text = masking.Mask(text);

        // A text file is pasted text too: known secret values in it are replaced before it is stored or sent.
        files = [.. files.Select(f => f.IsText ? f with { Data = Encoding.UTF8.GetBytes(masking.Mask(Encoding.UTF8.GetString(f.Data))) } : f)];

        if (request.Subject != null)
        {
            var (subject, subjectProblem) = await subjects.CollectAsync(request.Subject, cancellationToken);

            files.Add(subject ?? throw new AssistantException(subjectProblem));
        }

        if (request.ConversationId is { } conversationId)
            run.Conversation = await Conversations(run.Db, userId).FirstOrDefaultAsync(c => c.Id == conversationId, cancellationToken) ?? throw new AssistantException("Conversation not found.");
        else
        {
            var now = DateTime.UtcNow;

            var title = text.Length > 0 ? text : string.Join(", ", files.Select(f => f.Name));

            run.Conversation = new AiConversation { Id = Guid.CreateVersion7(), ProjectId = projectContext.ProjectId, UserId = userId, Title = title.Length > 80 ? title[..80] : title, CreatedAt = now, UpdatedAt = now };
            run.Db.AiConversations.Add(run.Conversation);

            await run.Db.SaveChangesAsync(cancellationToken);
        }

        await run.Events.WriteAsync(new AssistantEventDto { Type = "conversation", ConversationId = run.Conversation.Id }, cancellationToken);

        await HoldAsync(run, async cancellationToken =>
        {
            if (run.Conversation.UsedTokens >= _options.MaxConversationTokens)
                throw new AssistantException($"This conversation reached its size limit ({_options.MaxConversationTokens:N0} tokens, counted on every model call). This is a limit per conversation, not the AI budget; start a new conversation to go on. The limit is set by {AssistantOptions.SectionKey}:MaxConversationTokens.");

            await CloseOpenCallsAsync(run, cancellationToken);
            var message = await AddMessageAsync(run, AiConversationRole.User, text, null, cancellationToken, run.Page, editor == null ? null : masking.Mask(editor));

            if (files.Count > 0)
            {
                var attached = files.Select((f, position) => new AiConversationAttachment
                {
                    Id = Guid.CreateVersion7(),
                    ProjectId = run.Conversation.ProjectId,
                    ConversationId = run.Conversation.Id,
                    MessageId = message.Id,
                    Position = position,
                    Name = f.Name,
                    MediaType = f.MediaType,
                    Size = f.Data.Length,
                    Data = f.Data,
                    CreatedAt = message.CreatedAt
                }).ToList();

                run.Db.AiConversationAttachments.AddRange(attached);
                await run.Db.SaveChangesAsync(cancellationToken);

                await run.Events.WriteAsync(new AssistantEventDto { Type = "attachments", Text = JsonSerializer.Serialize(attached.Select(a => new AssistantAttachmentDto { Id = a.Id, Name = a.Name, MediaType = a.MediaType, Size = a.Size }), JsonSerializerOptions.Web) }, cancellationToken);
            }

            // A small model always gets the request written out. A question about a subject says what it wants by itself.
            if (request.Subject == null && (_options.RefineRequests || run.Profile.Tier == AiModelTier.Small) && await RefineAsync(run, message, cancellationToken) is { Asks: true } refinement)
            {
                // A question decides what is done: the main model is not asked until the user answers it.
                var question = await AddMessageAsync(run, AiConversationRole.Assistant, refinement.Question, null, cancellationToken);
                await run.Events.WriteAsync(new AssistantEventDto { Type = "clarify", Text = question.Text, Options = [.. refinement.Options] }, cancellationToken);
                await run.Events.WriteAsync(new AssistantEventDto { Type = "done", Reason = "clarify" }, cancellationToken);

                return;
            }

            // Its text comes from a button, so it does not show the language the user writes in.
            if (request.Subject != null)
                await KeepUnderstoodAsync(run, message, AssistantRefiner.AnswerIn(await UsersLanguageAsync(run, userId, cancellationToken)), cancellationToken);

            await ContinueAsync(run, cancellationToken);
        }, cancellationToken);
    }

    private async Task DecideCoreAsync(Run run, int userId, AssistantDecisionRequest request, CancellationToken cancellationToken)
    {
        run.Connection = await GetConnectionAsync(run, request.ConnectionId, cancellationToken);
        run.QuickConnection = await QuickConnectionAsync(run, cancellationToken);
        run.Conversation = await Conversations(run.Db, userId).FirstOrDefaultAsync(c => c.Id == request.ConversationId, cancellationToken) ?? throw new AssistantException("Conversation not found.");
        run.EditorKind = AssistantEditor.Kind(request.EditorKind);
        run.Approval = AssistantApproval.Normalize(request.Approval);

        await HoldAsync(run, async cancellationToken =>
        {
            var now = DateTime.UtcNow;

            // One statement decides: the call must be this user's, of this conversation and project, still waiting, not expired
            // and exactly the one that was shown. Whoever changes the row first wins; a second decision finds nothing to change.
            var taken = await run.Db.AiToolCalls
                                    .Where(c => c.Id == request.CallId
                                                && c.ConversationId == run.Conversation.Id
                                                && c.UserId == userId
                                                && c.ProjectId == projectContext.ProjectId
                                                && c.NeedsConfirmation
                                                && c.Status == AiToolCallStatus.AwaitingConfirmation
                                                && c.ArgumentsHash == request.Hash
                                                && c.ExpiresAt > now)
                                    .ExecuteUpdateAsync(s => s.SetProperty(c => c.Status, request.Approve ? AiToolCallStatus.Running : AiToolCallStatus.Rejected).SetProperty(c => c.DecidedAt, now), cancellationToken);

            if (taken != 1)
                throw new AssistantException("This call can no longer be decided. It was already decided, has expired or is not the one that was shown.");

            var call = await run.Db.AiToolCalls.AsTracking().FirstAsync(c => c.Id == request.CallId, cancellationToken);

            if (request.Approve)
                await RunConfirmedAsync(run, call);

            await run.Events.WriteAsync(new AssistantEventDto { Type = "tool", Call = ToDto(call) }, cancellationToken);

            if (await run.Db.AiToolCalls.AnyAsync(c => c.MessageId == call.MessageId && c.Status == AiToolCallStatus.AwaitingConfirmation, cancellationToken))
            {
                await run.Events.WriteAsync(new AssistantEventDto { Type = "done", Reason = "confirm" }, cancellationToken);

                return;
            }

            await AddMessageAsync(run, AiConversationRole.Tool, null, null, cancellationToken);
            await ContinueAsync(run, cancellationToken);
        }, cancellationToken);
    }

    /// <summary>
    /// Runs a call the user confirmed, with the stored arguments and nothing the request brought.
    /// </summary>
    private async Task RunConfirmedAsync(Run run, AiToolCall call)
    {
        // The arguments are what the user saw; a row that was changed since does not match its hash.
        var intact = call.ArgumentsHash == AssistantToolArguments.Hash(call.ToolName, call.Arguments, call.ConversationId, call.UserId, call.ProjectId);

        var result = intact ? await InvokeAsync(call, CancellationToken.None) : new AssistantToolResult("The call was changed after it was shown. It was not run.", true);

        call.Status = result.IsError ? AiToolCallStatus.Failed : AiToolCallStatus.Done;
        call.Result = result.Content;

        // The tool has run: its result is kept even when the browser is gone.
        await run.Db.SaveChangesAsync(CancellationToken.None);
    }

    /// <summary>
    /// Asks the model and runs read-only tools, and the changes the user let run at once, until it answers, needs a
    /// confirmation or reaches a limit.
    /// </summary>
    private async Task ContinueAsync(Run run, CancellationToken cancellationToken)
    {
        var lastUser = await run.Db.AiConversationMessages.Where(m => m.ConversationId == run.Conversation.Id && m.Role == AiConversationRole.User).MaxAsync(m => m.Sequence, cancellationToken);
        var turns = await run.Db.AiConversationMessages.CountAsync(m => m.ConversationId == run.Conversation.Id && m.Role == AiConversationRole.Assistant && m.Sequence > lastUser, cancellationToken);

        string nudge = null;

        while (true)
        {
            if (turns >= _options.MaxTurns)
            {
                await run.Events.WriteAsync(new AssistantEventDto { Type = "done", Reason = "turns" }, cancellationToken);

                return;
            }

            if (run.Conversation.UsedTokens >= _options.MaxConversationTokens)
                throw new AssistantException($"This conversation reached its size limit ({_options.MaxConversationTokens:N0} tokens, counted on every model call). This is a limit per conversation, not the AI budget; start a new conversation to go on. The limit is set by {AssistantOptions.SectionKey}:MaxConversationTokens.");

            await CompactIfNeededAsync(run, cancellationToken);

            var completion = await AskAsync(run, nudge, cancellationToken);
            var cutOff = completion.StopReason == "max_tokens";

            // Nothing to show and nothing to run: the model ended without a word, or spent its whole answer on reasoning or on
            // calls that were cut off. Kept as an answer, it would look as if the assistant ignored the user.
            if (string.IsNullOrWhiteSpace(completion.Text) && (cutOff || completion.ToolCalls.Count == 0))
            {
                _logger.Warning("The model {Model} gave an empty answer in conversation {Conversation} (stop reason {StopReason}, {OutputTokens} output tokens)", run.Connection.DefaultModel, run.Conversation.Id, completion.StopReason, completion.OutputTokens);

                if (nudge != null)
                    throw new AssistantException(cutOff ? "The model used up its answer before it said or did anything, twice. Ask for a smaller part, or choose another model." : "The model gave an empty answer twice. Send the message again, or choose another model.");

                nudge = cutOff ? _cutOffNudge : _emptyNudge;

                continue;
            }

            nudge = null;

            // Calls of an answer that was cut off may be incomplete, so neither they nor the answer's own format are kept.
            var message = await AddMessageAsync(run, AiConversationRole.Assistant, completion.Text, cutOff ? null : completion.ProviderContent, cancellationToken);

            turns++;

            if (cutOff || completion.ToolCalls.Count == 0)
            {
                await run.Events.WriteAsync(new AssistantEventDto { Type = "done", Reason = cutOff ? "max_tokens" : "end" }, cancellationToken);

                return;
            }

            var calls = await AddCallsAsync(run, message, completion.ToolCalls, cancellationToken);

            foreach (var call in calls.Where(c => c.Status == AiToolCallStatus.Queued))
            {
                // A change the user let run at once still shows what it changes.
                if (call.NeedsConfirmation)
                    await AddChangesAsync(run, call, cancellationToken);

                call.Status = AiToolCallStatus.Running;

                await run.Events.WriteAsync(new AssistantEventDto { Type = "tool", Call = ToDto(call) }, cancellationToken);

                var result = call.ToolName switch
                {
                    AssistantToolCatalog.FindTool => await FindToolsAsync(run, call, cancellationToken),
                    AssistantUiTools.OpenPage => await OpenPageAsync(run, call, cancellationToken),
                    AssistantUiTools.ShowResult => await ShowResultAsync(run, call, cancellationToken),
                    AssistantEditor.ProposeDraft => await ProposeDraftAsync(run, call, cancellationToken),
                    _ => await InvokeAsync(call, cancellationToken)
                };

                call.Status = result.IsError ? AiToolCallStatus.Failed : AiToolCallStatus.Done;
                call.Result = result.Content;

                await run.Db.SaveChangesAsync(cancellationToken);
                await run.Events.WriteAsync(new AssistantEventDto { Type = "tool", Call = ToDto(call) }, cancellationToken);
            }

            var waiting = calls.Where(c => c.Status == AiToolCallStatus.AwaitingConfirmation).ToList();

            if (waiting.Count > 0)
            {
                foreach (var call in waiting)
                {
                    await AddChangesAsync(run, call, cancellationToken);
                    await run.Events.WriteAsync(new AssistantEventDto { Type = "confirm", Call = ToDto(call) }, cancellationToken);
                }

                await run.Events.WriteAsync(new AssistantEventDto { Type = "done", Reason = "confirm" }, cancellationToken);

                return;
            }

            await AddMessageAsync(run, AiConversationRole.Tool, null, null, cancellationToken);
        }
    }

    // Sent after an answer with nothing in it, once. Neither it nor the empty answer is stored.
    private const string _emptyNudge = "<system-note>Your last answer was empty. Go on with the user's request: call the tools it needs, or answer.</system-note>";
    private const string _cutOffNudge = "<system-note>Your last answer reached its length limit before anything usable came out. Go on with the user's request in smaller steps: reason briefly, and make fewer or shorter calls at a time.</system-note>";

    private async Task<AiCompletion> AskAsync(Run run, string nudge, CancellationToken cancellationToken)
    {
        run.Memories ??= [.. (await memory.RecentAsync(run.Conversation.UserId, AssistantPrompt.MaxMemories, cancellationToken)).Select(m => (m.ForProject, m.Topic, m.Text))];

        var systemPrompt = AssistantPrompt.Build(UserName, projectContext.ProjectSlug, run.Memories, run.Profile.Tier == AiModelTier.Small);
        var promptHash = Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes($"{run.Connection.Id}\n{run.Connection.DefaultModel}\n{systemPrompt}")));
        var stable = run.Conversation.PromptHash == promptHash;

        if (!stable)
        {
            // Reasoning of earlier turns was signed for other instructions or another model: this call goes without it.
            run.Conversation.PromptHash = promptHash;
            await run.Db.AiConversations.Where(c => c.Id == run.Conversation.Id).ExecuteUpdateAsync(s => s.SetProperty(c => c.PromptHash, promptHash), cancellationToken);
        }

        var messages = await BuildMessagesAsync(run, cancellationToken);

        if (nudge != null)
            messages.Add(new AiMessage { Role = AiMessageRole.User, Text = nudge });

        var request = new AiCompletionRequest
        {
            // Everything up to the newest message reads the same in every call of the conversation (instructions, tools in a
            // fixed order, earlier messages as stored), so the provider can answer it from its prompt cache.
            SystemPrompt = systemPrompt,
            Messages = messages,
            Tools = [.. ToolsFor(run).Select(t => new AiToolDefinition(t.Name, t.Description, t.InputSchema))],
            MaxTokens = _options.MaxOutputTokens,
            CacheKey = run.Conversation.Id.ToString("N"),
            StableSystemPrompt = stable,
        };

        var text = new StringBuilder();
        AiCompletion completion = null;

        try
        {
            await foreach (var item in client.StreamAsync(run.Connection, request, new AiCallContext { Operation = "assistant", UserName = UserName, TimeoutSeconds = _options.ModelTimeoutSeconds }, cancellationToken))
            {
                completion = item.Completion ?? completion;

                if (string.IsNullOrEmpty(item.Text))
                    continue;

                text.Append(item.Text);

                await run.Events.WriteAsync(new AssistantEventDto { Type = "text", Text = item.Text }, cancellationToken);
            }
        }
        catch when (completion == null && text.Length > 0)
        {
            // Stopped or broken off: what was shown stays in the conversation.
            await CountTokensAsync(run, request, null, text.Length);
            await AddMessageAsync(run, AiConversationRole.Assistant, text.ToString(), null, CancellationToken.None);

            throw;
        }

        completion ??= new AiCompletion { Text = text.ToString() };

        await CountTokensAsync(run, request, completion, text.Length);

        return completion;
    }

    private static async Task CountTokensAsync(Run run, AiCompletionRequest request, AiCompletion completion, int textLength)
    {
        // Roughly four characters a token where the provider reported nothing. Input read from the prompt cache costs about a
        // tenth, and counts as much.
        // A request with a prompt instead of messages (the pre-layer, summaries) is counted the same way.
        var input = Math.Max(0, completion?.InputTokens ?? ((request.Messages?.Sum(m => (m.Text?.Length ?? 0) + m.ToolResults.Sum(r => r.Content?.Length ?? 0)) ?? request.Prompt?.Length ?? 0) / 4));
        var cached = Math.Clamp(completion?.CacheReadTokens ?? 0, 0, input);
        var used = input - cached + cached / 10 + (completion?.OutputTokens ?? textLength / 4);

        run.Conversation.UsedTokens += used;

        await run.Db.AiConversations.Where(c => c.Id == run.Conversation.Id).ExecuteUpdateAsync(s => s.SetProperty(c => c.UsedTokens, c => c.UsedTokens + used), CancellationToken.None);
    }

    /// <summary>
    /// The conversation as the model gets it. Messages are only ever added, so earlier parts stay as they were sent.
    /// </summary>
    private static async Task<List<AiMessage>> BuildMessagesAsync(Run run, CancellationToken cancellationToken)
    {
        var (summary, stored) = await StoredAsync(run, cancellationToken);
        var calls = (await run.Db.AiToolCalls.AsNoTracking().Where(c => c.ConversationId == run.Conversation.Id).OrderBy(c => c.Position).ToListAsync(cancellationToken)).ToLookup(c => c.MessageId);
        var userMessages = stored.Where(m => m.Role == AiConversationRole.User).Select(m => m.Id).ToList();
        var files = (await run.Db.AiConversationAttachments.AsNoTracking().Where(a => userMessages.Contains(a.MessageId)).OrderBy(a => a.Position).ToListAsync(cancellationToken)).ToLookup(a => a.MessageId);
        var messages = new List<AiMessage>();
        var lastAssistant = Guid.Empty;

        foreach (var message in stored)
        {
            if (IsEmpty(message, calls))
                continue;

            if (message.Role == AiConversationRole.Assistant)
                lastAssistant = message.Id;

            // The summary stands before the first message the model still gets, which is always one of the user's.
            var prefix = summary != null && messages.Count == 0 ? AssistantCompaction.Prefix(summary.Text) : string.Empty;

            // Next to the data of a subject the language of the answer comes last: small models lose it before a long English text.
            var understood = message.Understood == null ? null : $"\n\n{message.Understood}";
            var aboutSubject = files[message.Id].Any(f => AssistantSubjects.IsSubject(f.MediaType));

            messages.Add(new AiMessage
            {
                Role = (AiMessageRole)message.Role,
                Text = message.Role == AiConversationRole.User
                    ? $"{prefix}{AssistantPrompt.Context(message.CreatedAt, message.Page)}\n{message.Text}{(aboutSubject ? string.Empty : understood)}{(message.Editor == null ? string.Empty : $"\n\n{message.Editor}")}{TextFiles(files[message.Id])}{(aboutSubject ? understood : string.Empty)}"
                    : message.Text,
                Attachments = [.. files[message.Id].Where(f => !AssistantAttachments.GoesAsText(f.MediaType)).Select(f => new AiAttachment(f.Name, f.MediaType, f.Data))],
                ToolCalls = message.Role == AiConversationRole.Assistant ? [.. calls[message.Id].Select(c => new Fulow.Ai.AiToolCall(c.CallId, c.ToolName, c.Arguments))] : [],
                ToolResults = message.Role == AiConversationRole.Tool ? [.. calls[lastAssistant].Select(c => new AiToolResult(c.CallId, c.ToolName, ResultFor(c), c.Status != AiToolCallStatus.Done))] : [],
                ProviderContent = message.ProviderContent == null || message.ProviderContentType == null ? null : new AiProviderContent((AiProviderType)message.ProviderContentType, message.ProviderContent)
            });
        }

        return messages;
    }

    /// <summary>An answer with nothing in it, as earlier versions stored them.</summary>
    private static bool IsEmpty(AiConversationMessage message, ILookup<Guid, AiToolCall> calls) => message.Role == AiConversationRole.Assistant && string.IsNullOrWhiteSpace(message.Text) && !calls[message.Id].Any();

    private static string TextFiles(IEnumerable<AiConversationAttachment> files)
        => string.Concat(files.Where(f => AssistantAttachments.GoesAsText(f.MediaType))
                              .Select(f => (f.MediaType, f.Name, Text: Encoding.UTF8.GetString(f.Data)))
                              .Select(f => $"\n\n{(AssistantSubjects.IsSubject(f.MediaType) ? AssistantSubjects.Block(f.MediaType, f.Name, f.Text) : AssistantAttachments.TextBlock(f.Name, f.Text))}"));

    /// <summary>
    /// The latest summary, if any, and the messages the model gets: those after what the summary covers, without summaries.
    /// </summary>
    private static async Task<(AiConversationMessage Summary, List<AiConversationMessage> Messages)> StoredAsync(Run run, CancellationToken cancellationToken)
    {
        var stored = await run.Db.AiConversationMessages.AsNoTracking().Where(m => m.ConversationId == run.Conversation.Id).OrderBy(m => m.Sequence).ToListAsync(cancellationToken);
        var summary = stored.LastOrDefault(m => m.Role == AiConversationRole.Summary);
        var after = summary?.SummaryUpTo ?? 0;

        return (summary, [.. stored.Where(m => m.Role != AiConversationRole.Summary && m.Sequence > after)]);
    }

    /// <summary>
    /// Summarizes the older turns when the conversation has grown past <see cref="AssistantOptions.CompactAtTokens"/>. The
    /// newest turns stay; the model gets the summary in place of the rest. A failed summary leaves the conversation as it was.
    /// </summary>
    private async Task CompactIfNeededAsync(Run run, CancellationToken cancellationToken)
    {
        var (summary, stored) = await StoredAsync(run, cancellationToken);
        var calls = (await run.Db.AiToolCalls.AsNoTracking().Where(c => c.ConversationId == run.Conversation.Id).OrderBy(c => c.Position).ToListAsync(cancellationToken)).ToLookup(c => c.MessageId);

        var storedIds = stored.Select(m => m.Id).ToList();
        var files = (await run.Db.AiConversationAttachments.AsNoTracking().Where(a => storedIds.Contains(a.MessageId)).Select(a => new { a.MessageId, a.Name, a.MediaType, a.Size }).ToListAsync(cancellationToken)).ToLookup(a => a.MessageId);

        // An image is about 1,600 tokens whatever its size; a PDF about one per three bytes of text it holds, guessed from its size.
        var size = AssistantCompaction.Tokens(summary?.Text)
                   + stored.Sum(m => AssistantCompaction.Tokens(m.Text) + calls[m.Id].Sum(c => AssistantCompaction.Tokens(c.Arguments) + AssistantCompaction.Tokens(c.Result)))
                   + stored.Sum(m => files[m.Id].Sum(f => f.MediaType == AssistantAttachments.TextType ? f.Size / 4 : f.MediaType == AiAttachment.Pdf ? f.Size / 40 : 1_600))
                   + ToolsFor(run).Sum(t => AssistantCompaction.Tokens(t.Description) + AssistantCompaction.Tokens(t.InputSchema));

        if (size < run.Profile.CompactAt(_options.CompactAtTokens))
            return;

        var messages = stored.Select(m => new AssistantCompaction.Message(m.Sequence, m.Role, files[m.Id].Any() ? $"{m.Text}\n(attached: {string.Join(", ", files[m.Id].Select(f => f.Name))})" : m.Text, [.. calls[m.Id].Select(c => new AssistantCompaction.Call(c.ToolName, c.Arguments, c.Result))])).ToList();

        if (AssistantCompaction.Cutoff(messages, _options.KeepTurnsOnCompaction) is not { } upTo)
            return;

        var request = new AiCompletionRequest
        {
            SystemPrompt = AssistantCompaction.Instructions,
            Prompt = AssistantCompaction.Transcript(summary?.Text, messages.Where(m => m.Sequence <= upTo)),
            MaxTokens = 4_000,
            Cache = AiCachePolicy.Off,
        };

        AiCompletion completion;

        try
        {
            completion = await client.CompleteAsync(run.QuickConnection ?? run.Connection, request, new AiCallContext { Operation = "assistant-summary", UserName = UserName, TimeoutSeconds = _options.ModelTimeoutSeconds }, cancellationToken);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _logger.Warning(ex, "The assistant could not summarize conversation {Conversation}; it goes on in full", run.Conversation.Id);

            return;
        }

        await CountTokensAsync(run, request, completion, completion.Text?.Length ?? 0);

        if (string.IsNullOrWhiteSpace(completion.Text) || completion.StopReason == "max_tokens")
            return;

        var message = await AddMessageAsync(run, AiConversationRole.Summary, masking.Mask(completion.Text.Trim()), null, cancellationToken);

        await run.Db.AiConversationMessages.Where(m => m.Id == message.Id).ExecuteUpdateAsync(s => s.SetProperty(m => m.SummaryUpTo, upTo), cancellationToken);
        await run.Events.WriteAsync(new AssistantEventDto { Type = "summary", Text = message.Text }, cancellationToken);
    }

    private static string ResultFor(AiToolCall call) => call.Status switch
    {
        AiToolCallStatus.Done or AiToolCallStatus.Failed => call.Result,
        AiToolCallStatus.Rejected => "The user refused this call. It was not run.",
        AiToolCallStatus.Running => "The server stopped while the tool was running. Whether it did anything is unknown.",
        _ => "The user did not confirm this call. It was not run."
    };

    private async Task<List<AiToolCall>> AddCallsAsync(Run run, AiConversationMessage message, IReadOnlyList<Fulow.Ai.AiToolCall> asked, CancellationToken cancellationToken)
    {
        var now = DateTime.UtcNow;
        var calls = new List<AiToolCall>();

        foreach (var item in asked)
        {
            var arguments = AssistantToolArguments.Normalize(item.Arguments);
            var known = _tools.TryGetValue(item.Name ?? string.Empty, out var tool);
            var asks = known && AssistantApproval.Asks(run.Approval, tool);

            var refusal = !known ? "There is no such tool."
                : arguments == null ? "The arguments are not a JSON object without repeated properties. Nothing was run."
                : calls.Count >= _options.MaxToolCallsPerTurn ? "Too many calls at once. Nothing was run."
                // A reference is filled in with the secret where the job runs, and the model decides where that is. Text
                // the assistant read can ask for that; the confirmation alone is too easy to give.
                // A draft only reaches the editor: the user sees the reference among its changes before saving it.
                : item.Name != AssistantEditor.ProposeDraft && SecretReferences.ContainsReference(arguments) ? "Arguments may not refer to secrets. Write secret references yourself. Nothing was run."
                : null;

            var call = new AiToolCall
            {
                Id = Guid.CreateVersion7(),
                ProjectId = run.Conversation.ProjectId,
                ConversationId = run.Conversation.Id,
                MessageId = message.Id,
                UserId = run.Conversation.UserId,
                Position = calls.Count,
                CallId = AiUsageRecorder.Limit(item.Id, 200),
                ToolName = AiUsageRecorder.Limit(string.IsNullOrEmpty(item.Name) ? "unknown" : item.Name, 200),
                Arguments = arguments ?? "{}",
                // From the tool's code and the mode the user picked. Nothing in the conversation has a say in it.
                NeedsConfirmation = known && !tool.IsReadOnly,
                Status = refusal != null ? AiToolCallStatus.Failed : asks ? AiToolCallStatus.AwaitingConfirmation : AiToolCallStatus.Queued,
                // A change the user let run at once is decided by that choice, when it is made.
                DecidedAt = refusal == null && known && !tool.IsReadOnly && !asks ? now : null,
                Result = refusal,
                CreatedAt = now
            };

            call.ArgumentsHash = AssistantToolArguments.Hash(call.ToolName, call.Arguments, call.ConversationId, call.UserId, call.ProjectId);

            if (call.Status == AiToolCallStatus.AwaitingConfirmation)
                call.ExpiresAt = now.AddMinutes(_options.ConfirmationMinutes);

            calls.Add(call);
        }

        run.Db.AiToolCalls.AddRange(calls);

        await run.Db.SaveChangesAsync(cancellationToken);

        // A tool the model called by name without finding it first is there from now on, with its schema.
        await LoadToolsAsync(run, calls.Where(c => c.Result == null).Select(c => c.ToolName), cancellationToken);

        return calls;
    }

    /// <summary>The tools of a model call: all of them, or the core set, what the conversation loaded and find_tools.</summary>
    private List<AssistantTool> ToolsFor(Run run)
    {
        var all = _tools.Values.Where(t => t.Name != AssistantToolCatalog.FindTool).ToList();

        return _options.ToolCatalog
            ? AssistantToolCatalog.ForCall(all, AssistantToolCatalog.Split(run.Conversation.LoadedTools))
            : [.. all.OrderBy(t => t.Name, StringComparer.Ordinal)];
    }

    private async Task<AssistantToolResult> FindToolsAsync(Run run, AiToolCall call, CancellationToken cancellationToken)
    {
        var all = _tools.Values.Where(t => t.Name != AssistantToolCatalog.FindTool).ToList();
        var (names, query) = AssistantToolCatalog.ReadArguments(call.Arguments);
        var found = AssistantToolCatalog.Search(all, names, query);

        await LoadToolsAsync(run, found.Select(t => t.Name), cancellationToken);

        return new AssistantToolResult(AssistantToolCatalog.Describe(found, AssistantToolCatalog.Missing(all, names)), false);
    }

    /// <summary>
    /// The pre-layer gave nothing for a message: its answer stays in the language of the messages before it.
    /// </summary>
    private static async Task KeepLanguageAsync(Run run, AiConversationMessage message, CancellationToken cancellationToken)
    {
        var earlier = await run.Db.AiConversationMessages.AsNoTracking()
                                  .Where(m => m.ConversationId == run.Conversation.Id && m.Sequence < message.Sequence && m.Role == AiConversationRole.User && m.Understood != null)
                                  .OrderByDescending(m => m.Sequence)
                                  .Select(m => m.Understood)
                                  .FirstOrDefaultAsync(cancellationToken);

        if (AssistantRefiner.LanguageOf(earlier) is { } language)
            await KeepUnderstoodAsync(run, message, AssistantRefiner.AnswerIn(language), cancellationToken);
    }

    /// <summary>
    /// The language the user last wrote to the assistant in, else the language of the panel.
    /// </summary>
    private async Task<string> UsersLanguageAsync(Run run, int userId, CancellationToken cancellationToken)
    {
        var last = await Conversations(run.Db, userId).AsNoTracking()
                        .SelectMany(c => run.Db.AiConversationMessages.Where(m => m.ConversationId == c.Id && m.Role == AiConversationRole.User && m.Understood != null))
                        .Where(m => !run.Db.AiConversationAttachments.Any(a => a.MessageId == m.Id && (a.MediaType == AssistantSubjects.ReportType || a.MediaType == AssistantSubjects.LogsType || a.MediaType == AssistantSubjects.ExecutionType)))
                        .OrderByDescending(m => m.CreatedAt)
                        .Select(m => m.Understood)
                        .Take(5)
                        .ToListAsync(cancellationToken);

        return last.Select(AssistantRefiner.LanguageOf).FirstOrDefault(l => l != null)
               ?? CultureInfo.GetCultureInfo(CultureInfo.CurrentUICulture.TwoLetterISOLanguageName).EnglishName;
    }

    private static async Task KeepUnderstoodAsync(Run run, AiConversationMessage message, string understood, CancellationToken cancellationToken)
    {
        message.Understood = understood.Length > 2000 ? understood[..2000] : understood;

        await run.Db.AiConversationMessages.Where(m => m.Id == message.Id).ExecuteUpdateAsync(s => s.SetProperty(m => m.Understood, message.Understood), cancellationToken);
    }

    /// <summary>
    /// The pre-layer: writes the user's message out with the end of the conversation, loads the tools it names and keeps the
    /// result with the message. Whatever goes wrong, the message goes on as it was written.
    /// </summary>
    private async Task<AssistantRefiner.Refinement> RefineAsync(Run run, AiConversationMessage message, CancellationToken cancellationToken)
    {
        var recent = await run.Db.AiConversationMessages.AsNoTracking()
                                 .Where(m => m.ConversationId == run.Conversation.Id && m.Sequence < message.Sequence && (m.Role == AiConversationRole.User || m.Role == AiConversationRole.Assistant) && m.Text != null && m.Text != "")
                                 .OrderByDescending(m => m.Sequence)
                                 .Take(AssistantRefiner.RecentMessages)
                                 .Select(m => new { m.Role, m.Text })
                                 .ToListAsync(cancellationToken);

        var request = new AiCompletionRequest
        {
            SystemPrompt = AssistantRefiner.Instructions,
            Prompt = AssistantRefiner.Input(recent.AsEnumerable().Reverse().Select(m => (m.Role == AiConversationRole.User, m.Text)), run.Page, message.Text),
            MaxTokens = 800,
            JsonOutput = true,
            Effort = "low",
            Cache = AiCachePolicy.Off,
        };

        AiCompletion completion;

        try
        {
            completion = await client.CompleteAsync(run.QuickConnection ?? run.Connection, request, new AiCallContext { Operation = "assistant-refine", UserName = UserName, TimeoutSeconds = _options.ModelTimeoutSeconds }, cancellationToken);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _logger.Warning(ex, "The assistant could not refine a message of conversation {Conversation}; it goes on as written", run.Conversation.Id);

            await KeepLanguageAsync(run, message, cancellationToken);

            return null;
        }

        await CountTokensAsync(run, request, completion, completion.Text?.Length ?? 0);

        if (AssistantRefiner.Read(completion.Text) is not { } refinement)
        {
            await KeepLanguageAsync(run, message, cancellationToken);

            return null;
        }

        var unclear = false;

        if (refinement.Asks)
        {
            if (AssistantRefiner.OptionsAreKnown(refinement, [.. recent.Select(m => m.Text), run.Page, message.Text]))
                return refinement;

            // Options it made up are not shown: the main model looks the real ones up and asks if it still has to.
            unclear = true;
            refinement = refinement with { Question = null, Options = [] };
        }

        if (unclear)
            await KeepUnderstoodAsync(run, message, AssistantRefiner.LookUp(refinement), cancellationToken);
        else if (refinement.Task != null)
        {
            await KeepUnderstoodAsync(run, message, masking.Mask(AssistantRefiner.Understood(refinement)), cancellationToken);
            await run.Events.WriteAsync(new AssistantEventDto { Type = "refined", Text = refinement.Task, Reason = refinement.Intent }, cancellationToken);
        }

        // The tools the request will need are there from the first call, so the model need not look for them.
        if (refinement.ToolGroups.Count > 0)
        {
            var all = _tools.Values.Where(t => t.Name != AssistantToolCatalog.FindTool).ToList();
            var found = AssistantToolCatalog.Search(all, [], $"{string.Join(' ', refinement.ToolGroups)} {refinement.Task}");

            await LoadToolsAsync(run, found.Select(t => t.Name), cancellationToken);
        }

        return refinement;
    }

    // The browser opens the page when the event arrives; the server only checks that it is a page of the interface.
    private static async Task<AssistantToolResult> OpenPageAsync(Run run, AiToolCall call, CancellationToken cancellationToken)
    {
        if (AssistantUiTools.ReadPath(call.Arguments) is not { } path)
            return new AssistantToolResult("That is not a page of the interface. Give a path that starts with /, such as /jobs/<id>.", true);

        await run.Events.WriteAsync(new AssistantEventDto { Type = "ui", Reason = "navigate", Text = path }, cancellationToken);

        return new AssistantToolResult($"Opened {path} for the user.", false);
    }

    // The editor shows the draft as its changes; the server only checks it as the editors check a draft.
    private static async Task<AssistantToolResult> ProposeDraftAsync(Run run, AiToolCall call, CancellationToken cancellationToken)
    {
        var (kind, draft, error) = AssistantEditor.Read(call.Arguments, run.EditorKind);

        if (error != null)
            return new AssistantToolResult(error, true);

        var payload = new System.Text.Json.Nodes.JsonObject
        {
            ["kind"] = kind,
            ["content"] = draft.Content,
            ["explanation"] = draft.Explanation,
        };

        await run.Events.WriteAsync(new AssistantEventDto { Type = "ui", Reason = "draft", Text = payload.ToJsonString() }, cancellationToken);

        return new AssistantToolResult("Shown in the editor as its changes. The user accepts or discards it there; nothing is saved until they save the editor. Tell them briefly what the draft changes.", false);
    }

    // Reads the data with the read-only tool, as the user, and sends it to the browser with how to draw it.
    private async Task<AssistantToolResult> ShowResultAsync(Run run, AiToolCall call, CancellationToken cancellationToken)
    {
        var (shown, error) = AssistantUiTools.ReadResult(call.Arguments);

        if (error != null)
            return new AssistantToolResult(error, true);

        var read = await InvokeAsync(new AiToolCall { ToolName = shown.Tool, Arguments = shown.Arguments, ProjectId = call.ProjectId }, cancellationToken);

        if (read.IsError)
            return read;

        System.Text.Json.Nodes.JsonNode data;

        try
        {
            data = System.Text.Json.Nodes.JsonNode.Parse(read.Content);
        }
        catch (System.Text.Json.JsonException)
        {
            return new AssistantToolResult("The data is too large to show. Ask the tool for less (a shorter period, fewer rows).", true);
        }

        var payload = new System.Text.Json.Nodes.JsonObject
        {
            ["kind"] = shown.Kind,
            ["title"] = shown.Title,
            ["tool"] = shown.Tool,
            ["arguments"] = shown.Arguments,
            ["path"] = shown.Path,
            ["chartType"] = shown.ChartType,
            ["xField"] = shown.XField,
            ["yFields"] = new System.Text.Json.Nodes.JsonArray([.. shown.YFields.Select(f => (System.Text.Json.Nodes.JsonNode)f)]),
            ["data"] = data,
        };

        await run.Events.WriteAsync(new AssistantEventDto { Type = "result", Text = payload.ToJsonString() }, cancellationToken);

        return new AssistantToolResult($"Shown to the user as a {shown.Kind} titled \"{shown.Title}\". The data:\n{AssistantCompaction.Cut(read.Content, 4_000)}", false);
    }

    private async Task LoadToolsAsync(Run run, IEnumerable<string> names, CancellationToken cancellationToken)
    {
        if (!_options.ToolCatalog)
            return;

        var loaded = AssistantToolCatalog.Split(run.Conversation.LoadedTools);
        var added = names.Where(n => _tools.ContainsKey(n) && n != AssistantToolCatalog.FindTool && !AssistantToolCatalog.Core.Contains(n) && !loaded.Contains(n))
                         .Distinct(StringComparer.Ordinal)
                         .ToList();

        if (added.Count == 0)
            return;

        // A small model keeps the tools loaded last; a large one keeps loading until the catalog's limit.
        var limit = Math.Min(AssistantToolCatalog.MaxLoaded, run.Profile.Tier == AiModelTier.Small ? run.Profile.MaxTools : AssistantToolCatalog.MaxLoaded);
        var kept = run.Profile.Tier == AiModelTier.Small
            ? [.. loaded.Except(added).Concat(added).TakeLast(limit)]
            : loaded.Concat(added.Take(Math.Max(0, limit - loaded.Count))).ToList();

        if (kept.Count == loaded.Count && kept.SequenceEqual(loaded))
            return;

        var stored = AssistantToolCatalog.Join(kept);

        run.Conversation.LoadedTools = stored;
        await run.Db.AiConversations.Where(c => c.Id == run.Conversation.Id).ExecuteUpdateAsync(s => s.SetProperty(c => c.LoadedTools, stored), cancellationToken);
    }

    private async Task<AssistantToolResult> InvokeAsync(AiToolCall call, CancellationToken cancellationToken)
    {
        // The last word, whatever led here: a call that needs a confirmation has been decided, or it does not run.
        if (!_tools.TryGetValue(call.ToolName, out var tool) || (!tool.IsReadOnly && (!call.NeedsConfirmation || call.DecidedAt == null || call.Status != AiToolCallStatus.Running)))
            return new AssistantToolResult("The call is not allowed. It was not run.", true);

        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);

        timeout.CancelAfter(TimeSpan.FromSeconds(_options.ToolTimeoutSeconds));

        AssistantToolResult result;

        try
        {
            result = await tools.InvokeAsync(call.ToolName, call.Arguments, timeout.Token);
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            return new AssistantToolResult("The tool took too long. Whether it did anything is unknown.", true);
        }

        await masking.LearnAsync(call.ProjectId, result.Content, cancellationToken);

        // Masked before it is cut: part of a secret would no longer match.
        var content = masking.Mask(result.Content) ?? string.Empty;

        if (content.Length > _options.MaxToolResultLength)
            content = $"{content[.._options.MaxToolResultLength]}\n[cut off: {content.Length - _options.MaxToolResultLength} more characters; ask for less]";

        return result with { Content = content };
    }

    /// <summary>
    /// Adds what the call would change, read as the user. Without it the arguments alone are shown.
    /// </summary>
    private async Task AddChangesAsync(Run run, AiToolCall call, CancellationToken cancellationToken)
    {
        if (!AssistantDraft.IsDraft(call.ToolName))
            return;

        try
        {
            string current = null;

            if (AssistantDraft.ReaderFor(call.ToolName) is { } reader)
            {
                using var arguments = JsonDocument.Parse(call.Arguments);

                if (!arguments.RootElement.TryGetProperty(reader.IdArgument, out var id))
                    return;

                var result = await tools.InvokeAsync(reader.Tool, JsonSerializer.Serialize(new Dictionary<string, JsonElement> { [reader.IdArgument] = id }), cancellationToken);

                if (result.IsError)
                    return;

                current = result.Content;
            }

            call.Changes = JsonSerializer.Serialize(AssistantDraft.Build(call.ToolName, call.Arguments, current));

            await run.Db.SaveChangesAsync(cancellationToken);
        }
        catch (JsonException ex)
        {
            _logger.Warning(ex, "The changes of the assistant's call {Tool} could not be shown", call.ToolName);
        }
    }

    /// <summary>
    /// Ends what the last answer left open: calls nobody confirmed are dropped, and every call gets a result, which providers
    /// require before the conversation can go on.
    /// </summary>
    private static async Task CloseOpenCallsAsync(Run run, CancellationToken cancellationToken)
    {
        var last = await run.Db.AiConversationMessages.AsNoTracking().Where(m => m.ConversationId == run.Conversation.Id).OrderByDescending(m => m.Sequence).FirstOrDefaultAsync(cancellationToken);

        if (last?.Role != AiConversationRole.Assistant)
            return;

        await run.Db.AiToolCalls.Where(c => c.MessageId == last.Id && (c.Status == AiToolCallStatus.AwaitingConfirmation || c.Status == AiToolCallStatus.Queued))
                                .ExecuteUpdateAsync(s => s.SetProperty(c => c.Status, AiToolCallStatus.Dropped), cancellationToken);

        if (await run.Db.AiToolCalls.AnyAsync(c => c.MessageId == last.Id, cancellationToken))
            await AddMessageAsync(run, AiConversationRole.Tool, null, null, cancellationToken);
    }

    private static async Task<AiConversationMessage> AddMessageAsync(Run run, AiConversationRole role, string text, AiProviderContent providerContent, CancellationToken cancellationToken, string page = null, string editor = null)
    {
        var sequence = await run.Db.AiConversationMessages.Where(m => m.ConversationId == run.Conversation.Id).MaxAsync(m => (int?)m.Sequence, cancellationToken) ?? 0;

        var message = new AiConversationMessage
        {
            Id = Guid.CreateVersion7(),
            ProjectId = run.Conversation.ProjectId,
            ConversationId = run.Conversation.Id,
            Sequence = sequence + 1,
            Role = role,
            Text = text,
            ProviderContent = providerContent?.Json,
            ProviderContentType = providerContent == null ? null : (AiConnectionProvider)providerContent.Provider,
            Page = page,
            Editor = editor,
            CreatedAt = DateTime.UtcNow
        };

        run.Db.AiConversationMessages.Add(message);

        await run.Db.SaveChangesAsync(cancellationToken);
        await run.Db.AiConversations.Where(c => c.Id == run.Conversation.Id).ExecuteUpdateAsync(s => s.SetProperty(c => c.UpdatedAt, DateTime.UtcNow), cancellationToken);

        return message;
    }

    private async Task<AiConnection> GetConnectionAsync(Run run, Guid connectionId, CancellationToken cancellationToken)
        => await run.Db.AiConnections.AsNoTracking().FirstOrDefaultAsync(c => c.Id == connectionId && c.ProjectId == projectContext.ProjectId && c.IsEnabled, cancellationToken)
           ?? throw new AssistantException("Choose an AI connection.");

    // The connection marked for quick steps, unless it is the conversation's own.
    private async Task<AiConnection> QuickConnectionAsync(Run run, CancellationToken cancellationToken)
        => await run.Db.AiConnections.AsNoTracking().FirstOrDefaultAsync(c => c.ProjectId == projectContext.ProjectId && c.IsEnabled && c.UseForQuickSteps && c.Id != run.Connection.Id, cancellationToken);

    /// <summary>
    /// Runs <paramref name="work"/> while no other request can work on the conversation.
    /// </summary>
    private async Task HoldAsync(Run run, Func<CancellationToken, Task> work, CancellationToken cancellationToken)
    {
        var holder = Guid.CreateVersion7();

        // Both times are the database's, so the clocks of the servers need not agree.
        var held = await run.Db.AiConversations.Where(c => c.Id == run.Conversation.Id && (c.BusyUntil == null || c.BusyUntil < DateTime.UtcNow))
                                               .ExecuteUpdateAsync(s => s.SetProperty(c => c.BusyUntil, c => DateTime.UtcNow.AddSeconds(_holdSeconds)).SetProperty(c => c.BusyBy, holder), cancellationToken);

        if (held == 0)
            throw new AssistantException("The assistant is still working on this conversation.");

        using var lost = new CancellationTokenSource();
        using var ended = new CancellationTokenSource();
        using var stop = new CancellationTokenSource();
        using var working = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, lost.Token, stop.Token);

        _running[run.Conversation.Id] = stop;

        var renewal = RenewAsync(run.Conversation.Id, holder, lost, ended.Token);

        try
        {
            // Read again: a request that ended just now may have used tokens.
            run.Conversation = await run.Db.AiConversations.AsNoTracking().FirstAsync(c => c.Id == run.Conversation.Id, cancellationToken);

            await work(working.Token);
        }
        catch (OperationCanceledException) when (stop.IsCancellationRequested && !cancellationToken.IsCancellationRequested)
        {
            // Stopped by the user.
            await run.Events.WriteAsync(new AssistantEventDto { Type = "stopped" }, CancellationToken.None);
        }
        catch (OperationCanceledException) when (lost.IsCancellationRequested && !cancellationToken.IsCancellationRequested)
        {
            throw new AssistantException("This server lost the conversation to another request.");
        }
        finally
        {
            _running.TryRemove(new KeyValuePair<Guid, CancellationTokenSource>(run.Conversation.Id, stop));

            await ended.CancelAsync();
            await renewal;

            await run.Db.AiConversations.Where(c => c.Id == run.Conversation.Id && c.BusyBy == holder)
                                        .ExecuteUpdateAsync(s => s.SetProperty(c => c.BusyUntil, (DateTime?)null).SetProperty(c => c.BusyBy, (Guid?)null), CancellationToken.None);
        }
    }

    /// <summary>
    /// Keeps the conversation held, and stops the work when that is no longer possible: another request may be working then.
    /// </summary>
    private async Task RenewAsync(Guid conversationId, Guid holder, CancellationTokenSource lost, CancellationToken ended)
    {
        var heldAt = Stopwatch.GetTimestamp();

        try
        {
            while (true)
            {
                await Task.Delay(_renewInterval, ended);

                var asked = Stopwatch.GetTimestamp();

                try
                {
                    await using var scope = scopeFactory.CreateAsyncScope();

                    var renewed = await Db(scope).AiConversations.Where(c => c.Id == conversationId && c.BusyBy == holder && c.BusyUntil > DateTime.UtcNow)
                                                                 .ExecuteUpdateAsync(s => s.SetProperty(c => c.BusyUntil, c => DateTime.UtcNow.AddSeconds(_holdSeconds)), ended);

                    if (renewed == 0)
                        break;

                    heldAt = asked;
                }
                catch (Exception ex) when (ex is not OperationCanceledException && Stopwatch.GetElapsedTime(heldAt) + _renewInterval < TimeSpan.FromSeconds(_holdSeconds))
                {
                    _logger.Warning(ex, "A conversation with the assistant could not be renewed, trying again");
                }
            }
        }
        catch (OperationCanceledException) when (ended.IsCancellationRequested)
        {
            return;
        }
        catch (Exception ex)
        {
            _logger.Error(ex, "A conversation with the assistant could not be renewed");
        }

        await lost.CancelAsync();
    }

    /// <summary>
    /// Runs <paramref name="work"/> beside the reader of its events and turns errors into an event.
    /// </summary>
    private async IAsyncEnumerable<AssistantEventDto> RunAsync(Func<Run, CancellationToken, Task> work, [EnumeratorCancellation] CancellationToken cancellationToken)
    {
        // Bounded, so a slow reader slows the work down instead of filling the memory.
        var channel = Channel.CreateBounded<AssistantEventDto>(256);

        using var stopped = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);

        var task = WorkAsync(work, channel.Writer, stopped.Token);

        try
        {
            await foreach (var item in channel.Reader.ReadAllAsync(cancellationToken))
                yield return item;
        }
        finally
        {
            await stopped.CancelAsync();
            await task;
        }
    }

    private async Task WorkAsync(Func<Run, CancellationToken, Task> work, ChannelWriter<AssistantEventDto> events, CancellationToken cancellationToken)
    {
        // Bookkeeping has a context of its own: tools use the request's.
        await using var scope = scopeFactory.CreateAsyncScope();

        try
        {
            if (projectContext.Kind != ProjectScopeKind.Resolved)
                throw new AssistantException("Select a project first.");

            _tools = (await tools.ListAsync(cancellationToken)).Where(t => t.Name != AssistantToolCatalog.FindTool).ToDictionary(t => t.Name, StringComparer.Ordinal);
            _tools[AssistantUiTools.OpenPage] = AssistantUiTools.OpenPageTool;
            _tools[AssistantUiTools.ShowResult] = AssistantUiTools.ShowResultTool;
            _tools[AssistantEditor.ProposeDraft] = AssistantEditor.ProposeDraftTool;
            _tools[AssistantToolCatalog.FindTool] = AssistantToolCatalog.Finder(_tools.Values.Where(t => !AssistantToolCatalog.Core.Contains(t.Name)));

            await work(new Run { Db = Db(scope), Events = events }, cancellationToken);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            // Stopped by the user, or the browser is gone.
        }
        catch (Exception ex)
        {
            if (ex is not (AssistantException or AiProviderException or SecretResolutionException))
                _logger.Error(ex, "The assistant failed");

            events.TryWrite(new AssistantEventDto
            {
                Type = "error",
                // Some providers repeat the key in their error.
                Text = ex is AssistantException or AiProviderException or SecretResolutionException ? masking.Mask(ex.Message) : "The assistant failed. The server log has the details."
            });
        }
        finally
        {
            events.TryComplete();
        }
    }

    private IQueryable<AiConversation> Conversations(FulowDbContext db, int userId) => db.AiConversations.AsNoTracking().Where(c => c.UserId == userId && c.ProjectId == projectContext.ProjectId);

    private static FulowDbContext Db(AsyncServiceScope scope) => scope.ServiceProvider.GetRequiredService<FulowDbContext>();

    private static AssistantToolCallDto ToDto(AiToolCall call) => new()
    {
        Id = call.Id,
        Tool = call.ToolName,
        Arguments = call.Arguments,
        Hash = call.ArgumentsHash,
        Status = call.Status == AiToolCallStatus.AwaitingConfirmation && call.ExpiresAt <= DateTime.UtcNow ? AiToolCallStatus.Dropped : call.Status,
        ExpiresAt = call.ExpiresAt,
        Changes = call.Changes == null ? null : JsonSerializer.Deserialize<List<AssistantChangeDto>>(call.Changes)
    };

    private sealed class Run
    {
        public FulowDbContext Db { get; init; }
        public ChannelWriter<AssistantEventDto> Events { get; init; }
        public AiConversation Conversation { get; set; }
        public AiConnection Connection { get; set; }

        /// <summary>The project's connection for quick steps (writing requests out, summaries), or null to use <see cref="Connection"/>.</summary>
        public AiConnection QuickConnection { get; set; }

        /// <summary>What the model of <see cref="Connection"/> can do.</summary>
        public AiModelProfile Profile => Connection?.Profile() ?? ModelProfiles.For(null);

        /// <summary>The page the user sent the message from, cleaned, or null.</summary>
        public string Page { get; set; }

        /// <summary>The kind of the editor attached to the conversation, if any: where a draft is shown.</summary>
        public string EditorKind { get; set; }

        /// <summary>Which changes wait for the user (<see cref="AssistantApproval"/>).</summary>
        public string Approval { get; set; } = AssistantApproval.Ask;

        /// <summary>The memories in the instructions, read once per request so that its calls read the same.</summary>
        public List<(bool ForProject, string Topic, string Text)> Memories { get; set; }
    }

    private sealed class AssistantException(string message) : Exception(message);
}
