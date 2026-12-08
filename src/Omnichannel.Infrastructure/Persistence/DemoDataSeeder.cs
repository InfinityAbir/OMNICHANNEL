using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Omnichannel.Application.Auth;
using Omnichannel.Domain.Automation;
using Omnichannel.Domain.Channels;
using Omnichannel.Domain.Contacts;
using Omnichannel.Domain.Conversations;
using Omnichannel.Domain.Knowledge;

namespace Omnichannel.Infrastructure.Persistence;

/// <summary>
/// Opt-in demo workspace for portfolio/review deployments. Reuses AuthService.RegisterAsync so
/// the tenant, owner membership, channel accounts and all default settings are created exactly as
/// they would be through the real sign-up flow, then adds coherent sample content. Idempotent by
/// demo email, and guarded by an advisory lock like RoleSeeder (concurrent starts are harmless).
/// </summary>
public sealed partial class DemoDataSeeder(
    AppDbContext db,
    AuthService authService,
    TimeProvider timeProvider,
    ILogger<DemoDataSeeder> logger)
{
    private const long SeedLockKey = 872364502;

    [LoggerMessage(Level = LogLevel.Information,
        Message = "Demo workspace for {Email} already exists — skipping seed.")]
    private static partial void LogAlreadySeeded(ILogger logger, string email);

    [LoggerMessage(Level = LogLevel.Information,
        Message = "Seeded demo workspace {Business} for {Email} with {Conversations} conversations.")]
    private static partial void LogSeeded(ILogger logger, string business, string email, int conversations);

    public async Task SeedAsync(
        string email,
        string password,
        string displayName,
        string businessName,
        string? confirmationLinkBase,
        CancellationToken cancellationToken)
    {
        var normalizedEmail = email.Trim().ToLowerInvariant();
        var connection = db.Database.GetDbConnection();
        var openedHere = connection.State != System.Data.ConnectionState.Open;
        if (openedHere)
        {
            await connection.OpenAsync(cancellationToken);
        }

        await using (var command = connection.CreateCommand())
        {
            command.CommandText = $"SELECT pg_advisory_lock({SeedLockKey})";
            await command.ExecuteNonQueryAsync(cancellationToken);
        }

        try
        {
            if (await db.UserProfiles.AnyAsync(u => u.Email == normalizedEmail, cancellationToken))
            {
                LogAlreadySeeded(logger, normalizedEmail);
                return;
            }

            var registration = await authService.RegisterAsync(
                normalizedEmail,
                password,
                displayName,
                businessName,
                "Asia/Dhaka",
                confirmationLinkBase ?? string.Empty,
                cancellationToken);
            if (registration.Outcome != RegisterOutcome.Success)
            {
                throw new InvalidOperationException(
                    $"Demo registration failed ({registration.Outcome}): {string.Join(" ", registration.Errors)}");
            }

            var identity = await (
                from membership in db.Memberships.IgnoreQueryFilters()
                join user in db.UserProfiles on membership.UserId equals user.Id
                where user.Email == normalizedEmail
                select new { membership.TenantId, membership.UserId })
                .FirstAsync(cancellationToken);

            var tenantId = identity.TenantId;
            var channels = await db.ChannelAccounts
                .IgnoreQueryFilters()
                .Where(c => c.TenantId == tenantId)
                .ToListAsync(cancellationToken);
            var webChannelId = channels.First(c => c.Type == ChannelType.WebsiteChat).Id;

            var now = timeProvider.GetUtcNow();
            var tags = BuildTags(tenantId, now);
            db.Tags.AddRange(tags.Values);
            BuildConversations(tenantId, webChannelId, identity.UserId, tags, now);
            BuildKnowledge(tenantId, now);
            BuildAutomation(tenantId, now);

            await db.SaveChangesAsync(cancellationToken);
            LogSeeded(logger, businessName, normalizedEmail, DemoConversations.Length);
        }
        finally
        {
            await using (var command = connection.CreateCommand())
            {
                command.CommandText = $"SELECT pg_advisory_unlock({SeedLockKey})";
                await command.ExecuteNonQueryAsync(cancellationToken);
            }

            if (openedHere)
            {
                await connection.CloseAsync();
            }
        }
    }

    private static Dictionary<string, Tag> BuildTags(Guid tenantId, DateTimeOffset now)
    {
        var tags = new Dictionary<string, Tag>(StringComparer.OrdinalIgnoreCase);
        foreach (var name in new[] { "VIP", "Billing", "Technical", "Bug", "Onboarding", "Feature Request", "Follow-up" })
        {
            tags[name] = Tag.Create(tenantId, name, now);
        }

        return tags;
    }

    private void BuildConversations(
        Guid tenantId,
        Guid channelId,
        Guid ownerId,
        Dictionary<string, Tag> tags,
        DateTimeOffset now)
    {
        for (var index = 0; index < DemoConversations.Length; index++)
        {
            var spec = DemoConversations[index];
            var contactCreatedAt = now.AddMinutes(-spec.Messages[^1].MinutesAgo - 10);
            var contact = Contact.Create(tenantId, spec.ContactName, contactCreatedAt);
            contact.TouchLastInteraction(now.AddMinutes(-spec.Messages[^1].MinutesAgo));
            db.Contacts.Add(contact);
            db.ContactIdentifiers.Add(ContactIdentifier.Create(
                tenantId, contact.Id, ChannelType.WebsiteChat, $"demo-{index + 1:00}", contactCreatedAt));

            var conversation = Conversation.Create(tenantId, contact.Id, channelId, contactCreatedAt);
            conversation.ChangeStatus(spec.Status, now.AddMinutes(-spec.Messages[^1].MinutesAgo));
            conversation.SetPriority(spec.Priority, contactCreatedAt);
            if (spec.Assign)
            {
                conversation.AssignTo(ownerId, contactCreatedAt);
            }

            foreach (var (inbound, text, minutesAgo) in spec.Messages)
            {
                var messageAt = now.AddMinutes(-minutesAgo);
                var message = inbound
                    ? Message.CreateInbound(tenantId, conversation.Id, channelId, MessageSenderType.Customer, text, messageAt)
                    : Message.CreateOutbound(tenantId, conversation.Id, channelId, MessageSenderType.Agent, text, messageAt);
                if (!inbound)
                {
                    message.MarkSent(messageAt, $"demo-{index + 1:00}-{minutesAgo}");
                }

                db.Messages.Add(message);
                conversation.TouchLastMessage(messageAt, text);
            }

            db.Conversations.Add(conversation);
            foreach (var tagName in spec.TagNames)
            {
                if (tags.TryGetValue(tagName, out var tag))
                {
                    db.ConversationTags.Add(ConversationTag.Create(tenantId, conversation.Id, tag.Id, now));
                }
            }
        }
    }

    private void BuildKnowledge(Guid tenantId, DateTimeOffset now)
    {
        foreach (var (title, content) in DemoKnowledge)
        {
            db.KnowledgeDocuments.Add(KnowledgeDocument.Create(tenantId, title, content, now));
        }
    }

    private void BuildAutomation(Guid tenantId, DateTimeOffset now)
    {
        foreach (var (name, keyword, tagName, priority, escalate) in DemoRules)
        {
            db.AutomationRules.Add(AutomationRule.Create(tenantId, name, keyword, tagName, priority, escalate, now));
        }

        foreach (var (title, text) in DemoSavedReplies)
        {
            db.SavedReplies.Add(SavedReply.Create(tenantId, title, text, now));
        }
    }

    private sealed record DemoMessage(bool Inbound, string Text, int MinutesAgo);

    private sealed record DemoConversation(
        string ContactName,
        ConversationStatus Status,
        ConversationPriority Priority,
        bool Assign,
        string[] TagNames,
        DemoMessage[] Messages);

    private static readonly DemoConversation[] DemoConversations =
    [
        new("Sarah Chen", ConversationStatus.Escalated, ConversationPriority.High, true,
            ["VIP", "Billing", "Follow-up"],
            [
                new(true, "Hi! Our invoice for September shows two charges for the same seat. Can you check?", 240),
                new(false, "Thanks for flagging this, Sarah. I'm checking the billing history now and will update you shortly.", 235),
                new(true, "Appreciate it. This is blocking our finance team's close.", 228),
            ]),
        new("Marcus Johnson", ConversationStatus.Open, ConversationPriority.Urgent, false,
            ["Technical", "Bug"],
            [
                new(true, "Since this morning's upgrade, our API calls to /messages return 500 for about 1 in 5 requests.", 180),
                new(true, "Request IDs from our logs: req_8f21, req_9c04. Happy to share more.", 176),
            ]),
        new("Priya Nair", ConversationStatus.Open, ConversationPriority.Normal, false,
            ["Onboarding"],
            [
                new(true, "We're setting up the team this week. What's the fastest way to invite ten teammates?", 150),
                new(false, "You can invite teammates from Settings → Users. I can also walk you through roles if that helps.", 145),
                new(true, "Roles would be great — we need agents and one viewer.", 140),
            ]),
        new("Tomás Alvarez", ConversationStatus.Pending, ConversationPriority.High, true,
            ["Technical", "Bug", "Follow-up"],
            [
                new(true, "Our webhook endpoint received the same delivery three times yesterday. Is redelivery expected?", 320),
                new(false, "Yes — providers retry on non-2xx responses. We persist the provider event id so duplicates are ignored. Could you share the event id?", 310),
            ]),
        new("Emily Carter", ConversationStatus.WaitingForCustomer, ConversationPriority.Normal, false,
            ["VIP", "Feature Request"],
            [
                new(true, "Any update on bulk CSV export? Our reporting workflow would save hours each week.", 420),
                new(false, "It's on our roadmap. I've recorded your vote and will let you know when it ships.", 415),
            ]),
        new("Daniel Kim", ConversationStatus.Closed, ConversationPriority.Low, false,
            ["Technical"],
            [
                new(true, "The password reset link I got expired before I could use it.", 1500),
                new(false, "I've sent a fresh link — let me know if it works. I'm closing this conversation for now.", 1490),
            ]),
        new("Sarah Chen", ConversationStatus.Resolved, ConversationPriority.Normal, true,
            ["Billing"],
            [
                new(true, "Can we change the email that receives our invoices?", 900),
                new(false, "Done — invoices now go to billing@acme-support.example. Anything else?", 895),
            ]),
        new("Marcus Johnson", ConversationStatus.Open, ConversationPriority.Normal, false,
            ["Technical"],
            [
                new(true, "Your status page is showing last week's incident as active. Might be a caching issue.", 60),
            ]),
    ];

    private static readonly (string Title, string Content)[] DemoKnowledge =
    [
        ("Refund and billing policy",
            "Billing cycles run monthly. If a charge is duplicated or a seat is removed mid-cycle, " +
            "contact support with the invoice number. Approved refunds are returned to the original " +
            "payment method within 5-7 business days. Finance closing questions are escalated to an owner."),
        ("API rate limits",
            "The default plan allows 600 authenticated API requests per minute per user and 300 webhook " +
            "events per minute per provider IP. Responses include rate-limit headers. Retrying with " +
            "exponential backoff is recommended when a 429 is returned."),
        ("Inviting teammates and roles",
            "Owners and admins can invite teammates from Settings → Users. Owner can delete the tenant, " +
            "admins cannot. Agents can read and reply to conversations; viewers have read-only access to " +
            "inbox, channels, AI, knowledge, analytics and audit views."),
        ("Data retention and account deletion",
            "Tenants may schedule account deletion from Settings → Account. A 30-day cancellation window " +
            "applies before data is purged. Audit records and the tenant row are retained in anonymized " +
            "form so historical references remain valid."),
    ];

    private static readonly (string Name, string Keyword, string? TagName, ConversationPriority? Priority, bool Escalate)[] DemoRules =
    [
        ("Escalate refund requests", "refund", "Billing", ConversationPriority.High, true),
        ("Prioritize urgent bugs", "urgent", "Bug", ConversationPriority.Urgent, false),
        ("Route invitation questions", "invite", "Onboarding", null, false),
    ];

    private static readonly (string Title, string Text)[] DemoSavedReplies =
    [
        ("Billing acknowledgment",
            "Thanks for the details. I've escalated this to our billing owner and will follow up with " +
            "the invoice adjustment within one business day."),
        ("API incident response",
            "We're aware of elevated 500 responses on the messages endpoint and are investigating. " +
            "Please include request IDs where possible — they speed up diagnosis considerably."),
        ("Invitation steps",
            "Go to Settings → Users → Invite, enter their email, choose Agent or Viewer, and send. " +
            "They'll receive an email with a link to set their password."),
    ];
}
