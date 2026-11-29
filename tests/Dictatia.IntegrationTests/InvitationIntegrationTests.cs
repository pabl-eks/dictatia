using System.Collections.Concurrent;
using System.Net;
using System.Net.Http.Json;
using System.Text.RegularExpressions;
using Dictatia.Api.Identity.Api;
using Dictatia.Api.Identity.Application;
using Dictatia.Api.Identity.Domain;
using Dictatia.Api.Identity.Infrastructure;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Xunit;

namespace Dictatia.IntegrationTests;

public sealed class InvitationIntegrationTests(IdentityPostgresFixture postgres) : IClassFixture<IdentityPostgresFixture>
{
    [Fact]
    public async Task Invitation_recipient_language_is_inherited_from_admin_and_new_user_and_localizes_email()
    {
        await postgres.ResetAsync();
        using var factory = CreateFactory();
        using var admin = factory.CreateClient();
        await BootstrapAsync(admin);

        var languageResponse = await PutWithHeadersAsync(admin, "/api/v1/auth/preferred-language", await GetCsrfAsync(admin),
            new { preferredLanguage = "es-ES" });
        Assert.Equal(HttpStatusCode.NoContent, languageResponse.StatusCode);
        using (var restoredSession = factory.CreateClient())
        {
            await LoginAsync(restoredSession);
            Assert.Equal("es-ES", (await restoredSession.GetFromJsonAsync<AuthenticatedUserResponse>("/api/v1/auth/me"))?.PreferredLanguage);
        }

        var invitationResponse = await PostWithHeadersAsync(admin, "/api/v1/admin/invitations", await GetCsrfAsync(admin),
            new CreateInvitationRequest("miembro@example.com"), ("Idempotency-Key", "invite-key-spanish-1234"));
        Assert.Equal(HttpStatusCode.Created, invitationResponse.StatusCode);
        var invitation = await invitationResponse.Content.ReadFromJsonAsync<InvitationSummaryResponse>();
        Assert.Equal("es-ES", invitation?.PreferredLanguage);
        var sender = factory.Services.GetRequiredService<FakeEmailSender>();
        Assert.Contains("invitado a unirte a Dictatia", sender.InvitationMessages.Single().TextBody, StringComparison.OrdinalIgnoreCase);

        using var member = factory.CreateClient();
        Assert.Equal(HttpStatusCode.Accepted, (await PostAsync(member, "/api/v1/auth/invitations/otp/request", await GetCsrfAsync(member),
            new InvitationOtpRequest("miembro@example.com"))).StatusCode);
        var otpMessage = sender.OtpMessages.Single();
        Assert.Contains("código de verificación", otpMessage.TextBody, StringComparison.OrdinalIgnoreCase);
        var code = Regex.Match(otpMessage.TextBody, "código de verificación (\\d{6})", RegexOptions.IgnoreCase).Groups[1].Value;
        Assert.Matches("^[0-9]{6}$", code);

        var registration = await PostAsync(member, "/api/v1/auth/invitations/accept", await GetCsrfAsync(member),
            new InvitationRegistrationRequest("miembro@example.com", code, "Usuario Miembro", "Password123!"));
        Assert.Equal(HttpStatusCode.Created, registration.StatusCode);
        Assert.Equal("es-ES", (await registration.Content.ReadFromJsonAsync<AuthenticatedUserResponse>())?.PreferredLanguage);

        var explicitEnglish = await PostWithHeadersAsync(admin, "/api/v1/admin/invitations", await GetCsrfAsync(admin),
            new CreateInvitationRequest("english@example.com", "en"), ("Idempotency-Key", "invite-key-english-1234"));
        Assert.Equal(HttpStatusCode.Created, explicitEnglish.StatusCode);
        Assert.Equal("en", (await explicitEnglish.Content.ReadFromJsonAsync<InvitationSummaryResponse>())?.PreferredLanguage);
        Assert.Contains("You have been invited to join Dictatia", sender.InvitationMessages.Last().TextBody, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Admin_can_invite_member_and_member_can_register_with_email_otp()
    {
        await postgres.ResetAsync();
        using var factory = CreateFactory();
        using var admin = factory.CreateClient();
        Assert.Equal(HttpStatusCode.Created, (await PostAsync(admin, "/api/v1/auth/bootstrap", await GetCsrfAsync(admin), new BootstrapRequest("admin@example.com", "First Admin", "Password123!"))).StatusCode);

        var invitation = await PostWithHeadersAsync(admin, "/api/v1/admin/invitations", await GetCsrfAsync(admin), new CreateInvitationRequest("member@example.com"), ("Idempotency-Key", "invite-key-123456"));
        Assert.Equal(HttpStatusCode.Created, invitation.StatusCode);

        using var publicClient = factory.CreateClient();
        var otpResponse = await PostAsync(publicClient, "/api/v1/auth/invitations/otp/request", await GetCsrfAsync(publicClient), new InvitationOtpRequest("member@example.com"));
        Assert.Equal(HttpStatusCode.Accepted, otpResponse.StatusCode);
        var tooSoon = await PostAsync(publicClient, "/api/v1/auth/invitations/otp/request", await GetCsrfAsync(publicClient), new InvitationOtpRequest("member@example.com"));
        Assert.Equal(HttpStatusCode.TooManyRequests, tooSoon.StatusCode);
        var message = factory.Services.GetRequiredService<FakeEmailSender>().OtpMessages.Single();
        var code = Regex.Match(message.TextBody, "code (\\d{6})").Groups[1].Value;
        Assert.Equal("Dictatia verification code", message.Subject);
        Assert.Contains(code, message.TextBody, StringComparison.Ordinal);
        Assert.Contains("http://localhost:5173", message.HtmlBody, StringComparison.Ordinal);
        Assert.DoesNotContain("token", message.TextBody, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("password", message.HtmlBody, StringComparison.OrdinalIgnoreCase);
        using (var beforeRegistrationScope = factory.Services.CreateScope())
        {
            var beforeRegistrationDb = beforeRegistrationScope.ServiceProvider.GetRequiredService<DictatiaDbContext>();
            var challenge = await beforeRegistrationDb.OtpChallenges.SingleAsync();
            Assert.True(challenge.SentAtUtc is not null, $"sent={challenge.SentAtUtc}, failed={challenge.DeliveryFailedAtUtc}, code={code}");
        }

        using var weakPassword = await PostAsync(publicClient, "/api/v1/auth/invitations/accept", await GetCsrfAsync(publicClient),
            new InvitationRegistrationRequest("member@example.com", code, "Member User", "Password1234"));
        Assert.Equal(HttpStatusCode.UnprocessableEntity, weakPassword.StatusCode);
        var weakPasswordBody = await weakPassword.Content.ReadAsStringAsync();
        Assert.Contains("invitation_unavailable", weakPasswordBody, StringComparison.Ordinal);
        Assert.DoesNotContain("Password1234", weakPasswordBody, StringComparison.Ordinal);

        var registration = await PostAsync(publicClient, "/api/v1/auth/invitations/accept", await GetCsrfAsync(publicClient), new InvitationRegistrationRequest("member@example.com", code, "Member User", "Password123!"));
        Assert.True(registration.IsSuccessStatusCode, await registration.Content.ReadAsStringAsync());
        Assert.Equal("MEMBER", (await registration.Content.ReadFromJsonAsync<AuthenticatedUserResponse>())?.Role);

        using var scope = factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<DictatiaDbContext>();
        Assert.Equal(2, await db.Users.CountAsync());
        Assert.Equal(1, await db.Memberships.CountAsync(membership => membership.Role == WorkspaceRole.MEMBER));
        Assert.True(await db.Invitations.AnyAsync(invitation => invitation.ConsumedAtUtc != null));
        Assert.True(await db.OtpChallenges.AnyAsync(challenge => challenge.ConsumedAtUtc != null));
    }

    [Fact]
    public async Task Admin_can_create_more_than_five_invitations_without_triggering_the_normal_action_quota()
    {
        await postgres.ResetAsync();
        using var factory = CreateFactory();
        using var admin = factory.CreateClient();
        await BootstrapAsync(admin);

        for (var attempt = 0; attempt < 6; attempt++)
        {
            var response = await PostWithHeadersAsync(
                admin,
                "/api/v1/admin/invitations",
                await GetCsrfAsync(admin),
                new CreateInvitationRequest($"member-{attempt}@example.com"),
                ("Idempotency-Key", $"invite-action-limit-{attempt:D2}"));
            Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        }
    }

    [Fact]
    public async Task Unknown_email_otp_requests_allow_normal_retries_then_enforce_the_per_email_abuse_limit()
    {
        await postgres.ResetAsync();
        using var factory = CreateFactory();
        using var publicClient = factory.CreateClient();
        var csrf = await GetCsrfAsync(publicClient);

        for (var attempt = 0; attempt < 20; attempt++)
        {
            using var response = await PostAsync(
                publicClient,
                "/api/v1/auth/invitations/otp/request",
                csrf,
                new InvitationOtpRequest("unknown@example.com"));
            Assert.Equal(HttpStatusCode.Accepted, response.StatusCode);
        }

        using var limited = await PostAsync(
            publicClient,
            "/api/v1/auth/invitations/otp/request",
            csrf,
            new InvitationOtpRequest("unknown@example.com"));
        Assert.Equal(HttpStatusCode.TooManyRequests, limited.StatusCode);
        Assert.True(limited.Headers.TryGetValues("Retry-After", out var retryAfter));
        Assert.True(int.TryParse(retryAfter.Single(), out var seconds) && seconds > 0);
        var body = await limited.Content.ReadAsStringAsync();
        Assert.Contains("rate_limited", body, StringComparison.Ordinal);
        Assert.DoesNotContain("unknown@example.com", body, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task New_invitation_sends_safe_notification_and_records_sent_state()
    {
        await postgres.ResetAsync();
        using var factory = CreateFactory();
        using var admin = factory.CreateClient();
        await BootstrapAsync(admin);

        var response = await PostWithHeadersAsync(
            admin,
            "/api/v1/admin/invitations",
            await GetCsrfAsync(admin),
            new CreateInvitationRequest("member@example.com"),
            ("Idempotency-Key", "invite-key-email-1234"));

        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        var summary = await response.Content.ReadFromJsonAsync<InvitationSummaryResponse>();
        Assert.NotNull(summary);
        Assert.Equal("SENT", summary!.LastInvitationEmailDeliveryStatus);
        Assert.NotNull(summary.LastInvitationEmailAttemptAtUtc);

        var message = factory.Services.GetRequiredService<FakeEmailSender>().InvitationMessages.Single();
        Assert.Equal("You have been invited to join Dictatia", message.Subject);
        const string invitationRegistrationUrl = "http://localhost:5173/?flow=invitation-registration#email=member%40example.com";
        Assert.Contains(invitationRegistrationUrl, message.TextBody, StringComparison.Ordinal);
        Assert.Contains($"href=\"{invitationRegistrationUrl}\"", message.HtmlBody, StringComparison.Ordinal);
        Assert.Contains("Complete registration by invitation", message.HtmlBody, StringComparison.Ordinal);
        Assert.DoesNotContain("pre-filled", message.TextBody, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("pre-filled", message.HtmlBody, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("123456", message.TextBody, StringComparison.Ordinal);
        Assert.DoesNotContain("password", message.TextBody, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("token", message.HtmlBody, StringComparison.OrdinalIgnoreCase);

        using var scope = factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<DictatiaDbContext>();
        var invitation = await db.Invitations.SingleAsync();
        Assert.NotNull(invitation.InvitationEmailLastAttemptAtUtc);
        Assert.NotNull(invitation.InvitationEmailSentAtUtc);
        Assert.Null(invitation.InvitationEmailDeliveryFailedAtUtc);
        Assert.Null(invitation.InvitationEmailFailureCode);
        Assert.Null(invitation.InvitationEmailIdempotencyKey);
    }

    [Fact]
    public async Task Invitation_smtp_failure_keeps_invitation_and_returns_created()
    {
        await postgres.ResetAsync();
        using var factory = CreateFactory();
        using var admin = factory.CreateClient();
        await BootstrapAsync(admin);
        factory.Services.GetRequiredService<FakeEmailSender>().FailDelivery = true;

        var response = await PostWithHeadersAsync(
            admin,
            "/api/v1/admin/invitations",
            await GetCsrfAsync(admin),
            new CreateInvitationRequest("member@example.com"),
            ("Idempotency-Key", "invite-key-email-fail1"));

        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        var summary = await response.Content.ReadFromJsonAsync<InvitationSummaryResponse>();
        Assert.Equal("FAILED", summary!.LastInvitationEmailDeliveryStatus);
        using var scope = factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<DictatiaDbContext>();
        var invitation = await db.Invitations.SingleAsync();
        Assert.True(invitation.IsOpen(DateTime.UtcNow));
        Assert.Null(invitation.InvitationEmailSentAtUtc);
        Assert.Equal("smtp_delivery_failed", invitation.InvitationEmailFailureCode);
    }

    [Fact]
    public async Task Invitation_smtp_timeout_keeps_invitation_and_records_safe_failure()
    {
        await postgres.ResetAsync();
        using var factory = CreateFactory();
        using var admin = factory.CreateClient();
        await BootstrapAsync(admin);
        factory.Services.GetRequiredService<FakeEmailSender>().TimeoutDelivery = true;

        var response = await PostWithHeadersAsync(admin, "/api/v1/admin/invitations", await GetCsrfAsync(admin), new CreateInvitationRequest("member@example.com"), ("Idempotency-Key", "invite-key-email-timeout"));

        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        using var scope = factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<DictatiaDbContext>();
        var invitation = await db.Invitations.SingleAsync();
        Assert.Equal("smtp_timeout", invitation.InvitationEmailFailureCode);
        Assert.Equal("FAILED", invitation.GetInvitationEmailDeliveryStatus());
    }

    [Fact]
    public async Task Replaying_invitation_creation_does_not_send_a_second_notification()
    {
        await postgres.ResetAsync();
        using var factory = CreateFactory();
        using var admin = factory.CreateClient();
        await BootstrapAsync(admin);
        const string key = "invite-key-email-replay";

        var first = await PostWithHeadersAsync(admin, "/api/v1/admin/invitations", await GetCsrfAsync(admin), new CreateInvitationRequest("member@example.com"), ("Idempotency-Key", key));
        var replay = await PostWithHeadersAsync(admin, "/api/v1/admin/invitations", await GetCsrfAsync(admin), new CreateInvitationRequest("member@example.com"), ("Idempotency-Key", key));

        Assert.Equal(HttpStatusCode.Created, first.StatusCode);
        Assert.Equal(HttpStatusCode.Created, replay.StatusCode);
        Assert.Single(factory.Services.GetRequiredService<FakeEmailSender>().InvitationMessages);
    }

    [Fact]
    public async Task Resend_replay_returns_the_latest_result_before_sent_conflict()
    {
        await postgres.ResetAsync();
        using var factory = CreateFactory();
        using var admin = factory.CreateClient();
        await BootstrapAsync(admin);
        var sender = factory.Services.GetRequiredService<FakeEmailSender>();
        sender.FailDelivery = true;
        await CreateInvitationAsync(admin, "member@example.com", "invite-key-email-resend");
        sender.FailDelivery = false;

        Guid invitationId;
        using (var scope = factory.Services.CreateScope())
        {
            invitationId = await scope.ServiceProvider.GetRequiredService<DictatiaDbContext>().Invitations.Select(invitation => invitation.Id).SingleAsync();
        }

        using var anonymous = factory.CreateClient();
        var anonymousResponse = await PostWithHeadersAsync(anonymous, $"/api/v1/admin/invitations/{invitationId}/resend", await GetCsrfAsync(anonymous), new { }, ("Idempotency-Key", "resend-key-anonymous-1"));
        Assert.Equal(HttpStatusCode.Unauthorized, anonymousResponse.StatusCode);
        var missingCsrf = await PostWithHeadersAsync(admin, $"/api/v1/admin/invitations/{invitationId}/resend", string.Empty, new { }, ("Idempotency-Key", "resend-key-csrf-1234"));
        Assert.Equal(HttpStatusCode.Forbidden, missingCsrf.StatusCode);

        const string resendKey = "resend-key-email-1234";
        var first = await PostWithHeadersAsync(admin, $"/api/v1/admin/invitations/{invitationId}/resend", await GetCsrfAsync(admin), new { }, ("Idempotency-Key", resendKey));
        var replay = await PostWithHeadersAsync(admin, $"/api/v1/admin/invitations/{invitationId}/resend", await GetCsrfAsync(admin), new { }, ("Idempotency-Key", resendKey));
        var newOperation = await PostWithHeadersAsync(admin, $"/api/v1/admin/invitations/{invitationId}/resend", await GetCsrfAsync(admin), new { }, ("Idempotency-Key", "resend-key-email-5678"));

        Assert.Equal(HttpStatusCode.OK, first.StatusCode);
        Assert.Equal(HttpStatusCode.OK, replay.StatusCode);
        Assert.Equal(HttpStatusCode.Conflict, newOperation.StatusCode);
        Assert.Single(sender.InvitationMessages);
        Assert.Contains("SENT", await replay.Content.ReadAsStringAsync(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task Resend_requires_a_failed_or_stale_pending_attempt()
    {
        await postgres.ResetAsync();
        using var factory = CreateFactory();
        using var admin = factory.CreateClient();
        await BootstrapAsync(admin);
        await CreateInvitationAsync(admin, "member@example.com", "invite-key-email-null-state");

        Guid invitationId;
        using (var scope = factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<DictatiaDbContext>();
            invitationId = await db.Invitations.Select(invitation => invitation.Id).SingleAsync();
            await db.Database.ExecuteSqlInterpolatedAsync($"""
                UPDATE dictatia."Invitations"
                SET "InvitationEmailLastAttemptAtUtc" = NULL,
                    "InvitationEmailSentAtUtc" = NULL,
                    "InvitationEmailDeliveryFailedAtUtc" = NULL,
                    "InvitationEmailFailureCode" = NULL,
                    "InvitationEmailIdempotencyKey" = NULL
                WHERE "Id" = {invitationId}
                """);
        }

        var response = await PostWithHeadersAsync(
            admin,
            $"/api/v1/admin/invitations/{invitationId}/resend",
            await GetCsrfAsync(admin),
            new { },
            ("Idempotency-Key", "resend-key-email-null-1"));

        Assert.Equal(HttpStatusCode.UnprocessableEntity, response.StatusCode);
    }

    [Fact]
    public async Task Resend_can_recover_stale_pending_and_preserves_newer_concurrent_result()
    {
        await postgres.ResetAsync();
        using var factory = CreateFactory();
        using var admin = factory.CreateClient();
        await BootstrapAsync(admin);
        var sender = factory.Services.GetRequiredService<FakeEmailSender>();
        sender.FailDelivery = true;
        await CreateInvitationAsync(admin, "member@example.com", "invite-key-email-stale1");
        sender.FailDelivery = false;

        Guid invitationId;
        using (var scope = factory.Services.CreateScope())
        {
            invitationId = await scope.ServiceProvider.GetRequiredService<DictatiaDbContext>().Invitations.Select(invitation => invitation.Id).SingleAsync();
        }

        sender.BlockDelivery = true;
        var firstTask = PostWithHeadersAsync(admin, $"/api/v1/admin/invitations/{invitationId}/resend", await GetCsrfAsync(admin), new { }, ("Idempotency-Key", "resend-key-stale-1111"));
        await sender.DeliveryStarted.Task.WaitAsync(TimeSpan.FromSeconds(5));

        using (var scope = factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<DictatiaDbContext>();
            await db.Database.ExecuteSqlInterpolatedAsync($"UPDATE dictatia.\"Invitations\" SET \"InvitationEmailLastAttemptAtUtc\" = {DateTime.UtcNow.AddSeconds(-61)} WHERE \"Id\" = {invitationId}");
        }

        var secondTask = PostWithHeadersAsync(admin, $"/api/v1/admin/invitations/{invitationId}/resend", await GetCsrfAsync(admin), new { }, ("Idempotency-Key", "resend-key-stale-2222"));
        await sender.SecondDeliveryStarted.Task.WaitAsync(TimeSpan.FromSeconds(5));
        sender.ReleaseDelivery.TrySetResult(true);
        var responses = await Task.WhenAll(firstTask, secondTask);

        Assert.All(responses, response => Assert.Equal(HttpStatusCode.OK, response.StatusCode));
        using var finalScope = factory.Services.CreateScope();
        var finalDb = finalScope.ServiceProvider.GetRequiredService<DictatiaDbContext>();
        var invitation = await finalDb.Invitations.SingleAsync();
        Assert.Equal("resend-key-stale-2222", invitation.InvitationEmailIdempotencyKey);
        Assert.Equal("SENT", invitation.GetInvitationEmailDeliveryStatus());
    }

    [Fact]
    public async Task Invitation_creation_and_resend_limits_are_separate_and_bounded()
    {
        await postgres.ResetAsync();
        using var factory = CreateFactory();
        using var admin = factory.CreateClient();
        await BootstrapAsync(admin);
        var sender = factory.Services.GetRequiredService<FakeEmailSender>();
        sender.FailDelivery = true;

        for (var index = 0; index < 30; index++)
        {
            var response = await PostWithHeadersAsync(admin, "/api/v1/admin/invitations", await GetCsrfAsync(admin), new CreateInvitationRequest($"member{index}@example.com"), ("Idempotency-Key", $"invite-key-limit-{index:0000}"));
            Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        }

        var thirtyFirstCreate = await PostWithHeadersAsync(admin, "/api/v1/admin/invitations", await GetCsrfAsync(admin), new CreateInvitationRequest("member31@example.com"), ("Idempotency-Key", "invite-key-limit-0031"));
        Assert.Equal(HttpStatusCode.TooManyRequests, thirtyFirstCreate.StatusCode);

        List<Guid> invitationIds;
        using (var scope = factory.Services.CreateScope())
        {
            invitationIds = await scope.ServiceProvider.GetRequiredService<DictatiaDbContext>().Invitations.Select(invitation => invitation.Id).ToListAsync();
        }
        foreach (var invitationId in invitationIds)
        {
            var response = await PostWithHeadersAsync(admin, $"/api/v1/admin/invitations/{invitationId}/resend", await GetCsrfAsync(admin), new { }, ("Idempotency-Key", $"resend-key-limit-{invitationId:N}"));
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        }

        var thirtyFirstResend = await PostWithHeadersAsync(admin, $"/api/v1/admin/invitations/{invitationIds[0]}/resend", await GetCsrfAsync(admin), new { }, ("Idempotency-Key", "resend-key-limit-thirty-first"));
        Assert.Equal(HttpStatusCode.TooManyRequests, thirtyFirstResend.StatusCode);
    }

    [Fact]
    public async Task Concurrent_invitation_creation_for_an_email_creates_only_one_open_invitation()
    {
        await postgres.ResetAsync();
        using var factory = CreateFactory();
        using var bootstrapClient = factory.CreateClient();
        Assert.Equal(HttpStatusCode.Created, (await PostAsync(bootstrapClient, "/api/v1/auth/bootstrap", await GetCsrfAsync(bootstrapClient), new BootstrapRequest("admin@example.com", "First Admin", "Password123!"))).StatusCode);

        using var first = factory.CreateClient();
        using var second = factory.CreateClient();
        await LoginAsync(first);
        await LoginAsync(second);
        var responses = await Task.WhenAll(
            PostWithHeadersAsync(first, "/api/v1/admin/invitations", await GetCsrfAsync(first), new CreateInvitationRequest("member@example.com"), ("Idempotency-Key", "invite-key-first-1234")),
            PostWithHeadersAsync(second, "/api/v1/admin/invitations", await GetCsrfAsync(second), new CreateInvitationRequest("member@example.com"), ("Idempotency-Key", "invite-key-second-1234")));

        Assert.Equal(1, responses.Count(response => response.StatusCode == HttpStatusCode.Created));
        Assert.Equal(1, responses.Count(response => response.StatusCode == HttpStatusCode.Conflict));
        using var scope = factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<DictatiaDbContext>();
        Assert.Equal(1, await db.Invitations.CountAsync(invitation => invitation.NormalizedEmail == "MEMBER@EXAMPLE.COM"));
    }

    [Fact]
    public async Task Existing_users_and_pending_invitations_cannot_receive_duplicate_invitations()
    {
        await postgres.ResetAsync();
        using var factory = CreateFactory();
        using var admin = factory.CreateClient();
        await BootstrapAsync(admin);
        await CreateInvitationAsync(admin, "member@example.com", "invite-key-duplicate-1234");

        var duplicate = await PostWithHeadersAsync(admin, "/api/v1/admin/invitations", await GetCsrfAsync(admin), new CreateInvitationRequest("MEMBER@example.com"), ("Idempotency-Key", "invite-key-duplicate-5678"));
        var existingUser = await PostWithHeadersAsync(admin, "/api/v1/admin/invitations", await GetCsrfAsync(admin), new CreateInvitationRequest("admin@example.com"), ("Idempotency-Key", "invite-key-existing-1234"));

        Assert.Equal(HttpStatusCode.Conflict, duplicate.StatusCode);
        Assert.Equal(HttpStatusCode.Conflict, existingUser.StatusCode);
        using var scope = factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<DictatiaDbContext>();
        Assert.Equal(1, await db.Invitations.CountAsync());
    }

    [Fact]
    public async Task Failed_otp_attempts_are_counted_atomically_and_consumption_is_single_use()
    {
        await postgres.ResetAsync();
        using var factory = CreateFactory();
        using var admin = factory.CreateClient();
        await BootstrapAsync(admin);
        await CreateInvitationAsync(admin, "member@example.com", "invite-key-atomic-1234");
        using var publicClient = factory.CreateClient();
        await RequestOtpAsync(publicClient, "member@example.com");
        var sender = factory.Services.GetRequiredService<FakeEmailSender>();
        var code = Regex.Match(sender.OtpMessages.Single().TextBody, "code (\\d{6})").Groups[1].Value;

        var wrongClients = Enumerable.Range(0, 5).Select(_ => factory.CreateClient()).ToArray();
        var wrongRequests = new List<Task<HttpResponseMessage>>();
        foreach (var wrongClient in wrongClients)
        {
            wrongRequests.Add(PostAsync(wrongClient, "/api/v1/auth/invitations/accept", await GetCsrfAsync(wrongClient), new InvitationRegistrationRequest("member@example.com", "000000", "Member User", "Password123!")));
        }

        var wrongResponses = await Task.WhenAll(wrongRequests);
        foreach (var wrongClient in wrongClients) wrongClient.Dispose();
        Assert.All(wrongResponses, response => Assert.Equal(HttpStatusCode.UnprocessableEntity, response.StatusCode));

        using (var scope = factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<DictatiaDbContext>();
            var challenge = await db.OtpChallenges.SingleAsync();
            Assert.True(challenge.FailedAttemptCount == 5, $"attempts={challenge.FailedAttemptCount}, sent={challenge.SentAtUtc}, failed={challenge.DeliveryFailedAtUtc}");
        }

        var exhausted = await PostAsync(publicClient, "/api/v1/auth/invitations/accept", await GetCsrfAsync(publicClient), new InvitationRegistrationRequest("member@example.com", code, "Member User", "Password123!"));
        Assert.Equal(HttpStatusCode.UnprocessableEntity, exhausted.StatusCode);
    }

    [Fact]
    public async Task Concurrent_valid_registration_creates_at_most_one_member()
    {
        await postgres.ResetAsync();
        using var factory = CreateFactory();
        using var admin = factory.CreateClient();
        await BootstrapAsync(admin);
        await CreateInvitationAsync(admin, "member@example.com", "invite-key-concurrent-1234");
        using var publicClient = factory.CreateClient();
        await RequestOtpAsync(publicClient, "member@example.com");
        var sender = factory.Services.GetRequiredService<FakeEmailSender>();
        var code = Regex.Match(sender.OtpMessages.Single().TextBody, "code (\\d{6})").Groups[1].Value;

        using var first = factory.CreateClient();
        using var second = factory.CreateClient();
        var responses = await Task.WhenAll(
            PostAsync(first, "/api/v1/auth/invitations/accept", await GetCsrfAsync(first), new InvitationRegistrationRequest("member@example.com", code, "Member User", "Password123!")),
            PostAsync(second, "/api/v1/auth/invitations/accept", await GetCsrfAsync(second), new InvitationRegistrationRequest("member@example.com", code, "Member User", "Password123!")));

        Assert.Equal(1, responses.Count(response => response.StatusCode == HttpStatusCode.Created));
        Assert.Equal(1, responses.Count(response => response.StatusCode == HttpStatusCode.UnprocessableEntity));
        using var scope = factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<DictatiaDbContext>();
        Assert.Equal(1, await db.Memberships.CountAsync(membership => membership.Role == WorkspaceRole.MEMBER));
    }

    [Fact]
    public async Task A_new_otp_invalidates_the_previous_code()
    {
        await postgres.ResetAsync();
        using var factory = CreateFactory();
        using var admin = factory.CreateClient();
        await BootstrapAsync(admin);
        await CreateInvitationAsync(admin, "member@example.com", "invite-key-replacement-1234");
        using var publicClient = factory.CreateClient();

        await RequestOtpAsync(publicClient, "member@example.com");
        var sender = factory.Services.GetRequiredService<FakeEmailSender>();
        var firstCode = Regex.Match(sender.OtpMessages.Single().TextBody, "code (\\d{6})").Groups[1].Value;
        await Task.Delay(TimeSpan.FromSeconds(1.1));
        await RequestOtpAsync(publicClient, "member@example.com");
        var secondCode = sender.OtpMessages.Select(message => Regex.Match(message.TextBody, "code (\\d{6})").Groups[1].Value).Last();
        Assert.NotEqual(firstCode, secondCode);

        var stale = await PostAsync(publicClient, "/api/v1/auth/invitations/accept", await GetCsrfAsync(publicClient), new InvitationRegistrationRequest("member@example.com", firstCode, "Member User", "Password123!"));
        Assert.Equal(HttpStatusCode.UnprocessableEntity, stale.StatusCode);
        var current = await PostAsync(publicClient, "/api/v1/auth/invitations/accept", await GetCsrfAsync(publicClient), new InvitationRegistrationRequest("member@example.com", secondCode, "Member User", "Password123!"));
        Assert.Equal(HttpStatusCode.Created, current.StatusCode);
    }

    [Fact]
    public async Task Failed_user_creation_rolls_back_registration_state()
    {
        await postgres.ResetAsync();
        using var factory = CreateFactory();
        using var admin = factory.CreateClient();
        await BootstrapAsync(admin);
        await CreateInvitationAsync(admin, "member@example.com", "invite-key-rollback-1234");
        using var publicClient = factory.CreateClient();
        await RequestOtpAsync(publicClient, "member@example.com");
        var sender = factory.Services.GetRequiredService<FakeEmailSender>();
        var code = Regex.Match(sender.OtpMessages.Single().TextBody, "code (\\d{6})").Groups[1].Value;

        var invalidPassword = await PostAsync(publicClient, "/api/v1/auth/invitations/accept", await GetCsrfAsync(publicClient), new InvitationRegistrationRequest("member@example.com", code, "Member User", "lowercasepassword1"));
        Assert.Equal(HttpStatusCode.UnprocessableEntity, invalidPassword.StatusCode);
        using (var scope = factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<DictatiaDbContext>();
            Assert.Equal(1, await db.Users.CountAsync());
            Assert.False(await db.OtpChallenges.AnyAsync(challenge => challenge.ConsumedAtUtc != null));
            Assert.False(await db.Invitations.AnyAsync(invitation => invitation.ConsumedAtUtc != null));
        }

        var valid = await PostAsync(publicClient, "/api/v1/auth/invitations/accept", await GetCsrfAsync(publicClient), new InvitationRegistrationRequest("member@example.com", code, "Member User", "Password123!"));
        Assert.Equal(HttpStatusCode.Created, valid.StatusCode);
    }

    [Fact]
    public void Invalid_invitation_options_fail_application_startup()
    {
        using var factory = new WebApplicationFactory<Program>().WithWebHostBuilder(builder =>
        {
            builder.UseEnvironment("Testing");
            builder.ConfigureAppConfiguration((_, configuration) => configuration.AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["Database:ApplyMigrations"] = "false",
                ["Invitations:LifetimeDays"] = "0"
            }));
        });

        Assert.ThrowsAny<Exception>(() => factory.CreateClient());
    }

    [Fact]
    public async Task Unknown_and_valid_addresses_receive_the_same_generic_otp_response()
    {
        await postgres.ResetAsync();
        using var factory = CreateFactory();
        using var admin = factory.CreateClient();
        await BootstrapAsync(admin);
        await CreateInvitationAsync(admin, "member@example.com", "invite-key-generic-1234");

        using var validClient = factory.CreateClient();
        using var unknownClient = factory.CreateClient();
        var valid = await PostAsync(validClient, "/api/v1/auth/invitations/otp/request", await GetCsrfAsync(validClient), new InvitationOtpRequest("member@example.com"));
        var unknown = await PostAsync(unknownClient, "/api/v1/auth/invitations/otp/request", await GetCsrfAsync(unknownClient), new InvitationOtpRequest("unknown@example.com"));

        Assert.Equal(HttpStatusCode.Accepted, valid.StatusCode);
        Assert.Equal(HttpStatusCode.Accepted, unknown.StatusCode);
        Assert.Equal(await valid.Content.ReadAsStringAsync(), await unknown.Content.ReadAsStringAsync());
    }

    [Fact]
    public async Task Expired_invitation_can_be_replaced_and_revoked_invitation_cannot_request_otp()
    {
        await postgres.ResetAsync();
        using var factory = CreateFactory();
        using var admin = factory.CreateClient();
        await BootstrapAsync(admin);
        await CreateInvitationAsync(admin, "member@example.com", "invite-key-expiry-1234");

        Guid invitationId;
        using (var scope = factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<DictatiaDbContext>();
            var invitation = await db.Invitations.SingleAsync();
            invitationId = invitation.Id;
            await db.Database.ExecuteSqlInterpolatedAsync($"UPDATE dictatia.\"Invitations\" SET \"ExpiresAtUtc\" = NOW() - INTERVAL '1 second' WHERE \"Id\" = {invitationId}");
        }

        var replacement = await PostWithHeadersAsync(admin, "/api/v1/admin/invitations", await GetCsrfAsync(admin), new CreateInvitationRequest("MEMBER@example.com"), ("Idempotency-Key", "invite-key-expiry-5678"));
        Assert.Equal(HttpStatusCode.Created, replacement.StatusCode);

        using (var scope = factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<DictatiaDbContext>();
            Assert.True(await db.Invitations.Where(item => item.Id == invitationId).Select(item => item.ClosedAtUtc).SingleAsync() is not null);
            Assert.Equal(2, await db.Invitations.CountAsync(item => item.NormalizedEmail == "MEMBER@EXAMPLE.COM"));
        }

        Guid replacementInvitationId;
        using (var scope = factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<DictatiaDbContext>();
            replacementInvitationId = await db.Invitations
                .Where(item => item.NormalizedEmail == "MEMBER@EXAMPLE.COM" && item.Id != invitationId)
                .Select(item => item.Id)
                .SingleAsync();
        }
        var revoke = await PostAsync(admin, $"/api/v1/admin/invitations/{replacementInvitationId}/revoke", await GetCsrfAsync(admin), new { });
        Assert.Equal(HttpStatusCode.NoContent, revoke.StatusCode);

        using var publicClient = factory.CreateClient();
        var otp = await PostAsync(publicClient, "/api/v1/auth/invitations/otp/request", await GetCsrfAsync(publicClient), new InvitationOtpRequest("member@example.com"));
        Assert.Equal(HttpStatusCode.Accepted, otp.StatusCode);
        Assert.Empty(factory.Services.GetRequiredService<FakeEmailSender>().OtpMessages);
    }

    [Fact]
    public async Task Member_cannot_access_administrative_invitation_operations()
    {
        await postgres.ResetAsync();
        using var factory = CreateFactory();
        using var admin = factory.CreateClient();
        await BootstrapAsync(admin);
        await CreateInvitationAsync(admin, "member@example.com", "invite-key-member-denial-1234");

        using var publicClient = factory.CreateClient();
        await RequestOtpAsync(publicClient, "member@example.com");
        var sender = factory.Services.GetRequiredService<FakeEmailSender>();
        var code = Regex.Match(sender.OtpMessages.Single().TextBody, "code (\\d{6})").Groups[1].Value;
        var registration = await PostAsync(publicClient, "/api/v1/auth/invitations/accept", await GetCsrfAsync(publicClient), new InvitationRegistrationRequest("member@example.com", code, "Member User", "Password123!"));
        Assert.Equal(HttpStatusCode.Created, registration.StatusCode);

        var forbidden = await publicClient.GetAsync("/api/v1/admin/invitations");
        Assert.Equal(HttpStatusCode.Forbidden, forbidden.StatusCode);
        var resendForbidden = await PostWithHeadersAsync(publicClient, "/api/v1/admin/invitations/00000000-0000-0000-0000-000000000001/resend", await GetCsrfAsync(publicClient), new { }, ("Idempotency-Key", "resend-key-member-1234"));
        Assert.Equal(HttpStatusCode.Forbidden, resendForbidden.StatusCode);
    }

    [Fact]
    public async Task Smtp_failure_is_generic_and_a_later_request_can_recover()
    {
        await postgres.ResetAsync();
        using var factory = CreateFactory();
        using var admin = factory.CreateClient();
        await BootstrapAsync(admin);
        await CreateInvitationAsync(admin, "member@example.com", "invite-key-smtp-123456");
        var sender = factory.Services.GetRequiredService<FakeEmailSender>();
        sender.FailDelivery = true;

        using var publicClient = factory.CreateClient();
        var failedDelivery = await PostAsync(publicClient, "/api/v1/auth/invitations/otp/request", await GetCsrfAsync(publicClient), new InvitationOtpRequest("member@example.com"));
        Assert.Equal(HttpStatusCode.Accepted, failedDelivery.StatusCode);
        Assert.Contains("valid invitation", await failedDelivery.Content.ReadAsStringAsync(), StringComparison.Ordinal);

        using (var scope = factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<DictatiaDbContext>();
            Assert.True(await db.OtpChallenges.AnyAsync(challenge => challenge.DeliveryFailedAtUtc != null));
        }

        await Task.Delay(TimeSpan.FromSeconds(1.1));
        sender.FailDelivery = false;
        var recovered = await PostAsync(publicClient, "/api/v1/auth/invitations/otp/request", await GetCsrfAsync(publicClient), new InvitationOtpRequest("member@example.com"));
        Assert.Equal(HttpStatusCode.Accepted, recovered.StatusCode);
        Assert.Single(sender.OtpMessages);
    }

    [Fact]
    public async Task Protected_hmac_key_survives_application_restart()
    {
        await postgres.ResetAsync();
        var keyDirectory = Path.Combine(Path.GetTempPath(), "dictatia-tests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(keyDirectory);
        using var firstFactory = CreateFactory(keyDirectory);
        using var admin = firstFactory.CreateClient();
        await BootstrapAsync(admin);
        await CreateInvitationAsync(admin, "member@example.com", "invite-key-restart-1234");
        using var firstPublic = firstFactory.CreateClient();
        await RequestOtpAsync(firstPublic, "member@example.com");
        var sender = firstFactory.Services.GetRequiredService<FakeEmailSender>();
        var code = Regex.Match(sender.OtpMessages.Single().TextBody, "code (\\d{6})").Groups[1].Value;

        using var secondFactory = CreateFactory(keyDirectory);
        using var secondPublic = secondFactory.CreateClient();
        var registration = await PostAsync(secondPublic, "/api/v1/auth/invitations/accept", await GetCsrfAsync(secondPublic), new InvitationRegistrationRequest("member@example.com", code, "Member User", "Password123!"));

        Assert.True(registration.IsSuccessStatusCode, await registration.Content.ReadAsStringAsync());
    }

    [Fact]
    public async Task Deactivation_and_reactivation_invalidate_old_member_sessions()
    {
        await postgres.ResetAsync();
        using var factory = CreateFactory();
        using var admin = factory.CreateClient();
        await BootstrapAsync(admin);
        await CreateInvitationAsync(admin, "member@example.com", "invite-key-session-1234");
        using var member = factory.CreateClient();
        await RequestOtpAsync(member, "member@example.com");
        var sender = factory.Services.GetRequiredService<FakeEmailSender>();
        var code = Regex.Match(sender.OtpMessages.Single().TextBody, "code (\\d{6})").Groups[1].Value;
        var registration = await PostAsync(member, "/api/v1/auth/invitations/accept", await GetCsrfAsync(member), new InvitationRegistrationRequest("member@example.com", code, "Member User", "Password123!"));
        var memberResponse = await registration.Content.ReadFromJsonAsync<AuthenticatedUserResponse>();
        Assert.NotNull(memberResponse);

        using var adminSession = factory.CreateClient();
        await LoginAsync(adminSession);
        var deactivated = await PatchAsync(adminSession, $"/api/v1/admin/users/{memberResponse!.Id}", await GetCsrfAsync(adminSession), new UpdateUserStatusRequest(false));
        Assert.Equal(HttpStatusCode.OK, deactivated.StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await member.GetAsync("/api/v1/auth/me")).StatusCode);

        var reactivated = await PatchAsync(adminSession, $"/api/v1/admin/users/{memberResponse.Id}", await GetCsrfAsync(adminSession), new UpdateUserStatusRequest(true));
        Assert.Equal(HttpStatusCode.OK, reactivated.StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await member.GetAsync("/api/v1/auth/me")).StatusCode);
    }

    private WebApplicationFactory<Program> CreateFactory(string? keyDirectory = null) => new WebApplicationFactory<Program>().WithWebHostBuilder(builder =>
    {
        builder.UseEnvironment("Testing");
        builder.ConfigureAppConfiguration((_, configuration) => configuration.AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["ConnectionStrings:Postgres"] = postgres.Container.GetConnectionString(),
            ["Database:ApplyMigrations"] = "true",
            ["Invitations:LifetimeDays"] = "30",
            ["EmailVerification:MinimumRequestIntervalSeconds"] = "1",
            ["Smtp:Enabled"] = "false",
            ["Email:FromAddress"] = "noreply@example.test",
            ["PublicAppUrl"] = "http://localhost:5173",
            ["DataProtection:KeyDirectory"] = keyDirectory ?? Path.Combine(Path.GetTempPath(), "dictatia-tests", Guid.NewGuid().ToString("N"))
        }));
        builder.ConfigureTestServices(services =>
        {
            services.RemoveAll<IEmailSender>();
            services.AddSingleton<FakeEmailSender>();
            services.AddSingleton<IEmailSender>(provider => provider.GetRequiredService<FakeEmailSender>());
        });
    });

    private static async Task BootstrapAsync(HttpClient client)
    {
        var response = await PostAsync(client, "/api/v1/auth/bootstrap", await GetCsrfAsync(client), new BootstrapRequest("admin@example.com", "First Admin", "Password123!"));
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
    }

    private static async Task CreateInvitationAsync(HttpClient client, string email, string key)
    {
        var response = await PostWithHeadersAsync(client, "/api/v1/admin/invitations", await GetCsrfAsync(client), new CreateInvitationRequest(email), ("Idempotency-Key", key));
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
    }

    private static async Task RequestOtpAsync(HttpClient client, string email)
    {
        var response = await PostAsync(client, "/api/v1/auth/invitations/otp/request", await GetCsrfAsync(client), new InvitationOtpRequest(email));
        Assert.Equal(HttpStatusCode.Accepted, response.StatusCode);
    }

    private static async Task LoginAsync(HttpClient client)
    {
        var response = await PostAsync(client, "/api/v1/auth/login", await GetCsrfAsync(client), new LoginRequest("admin@example.com", "Password123!"));
        Assert.Equal(HttpStatusCode.NoContent, response.StatusCode);
    }

    private static async Task<string> GetCsrfAsync(HttpClient client)
    {
        var response = await client.GetAsync("/api/v1/auth/csrf");
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return (await response.Content.ReadFromJsonAsync<CsrfTokenResponse>())!.Token;
    }

    private static async Task<HttpResponseMessage> PostAsync(HttpClient client, string path, string csrf, object body)
    {
        return await PostWithHeadersAsync(client, path, csrf, body);
    }

    private static async Task<HttpResponseMessage> PostWithHeadersAsync(HttpClient client, string path, string csrf, object body, params (string Name, string Value)[] headers)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, path) { Content = JsonContent.Create(body) };
        request.Headers.Add("X-CSRF-TOKEN", csrf);
        foreach (var header in headers) request.Headers.Add(header.Name, header.Value);
        return await client.SendAsync(request);
    }

    private static async Task<HttpResponseMessage> PutWithHeadersAsync(HttpClient client, string path, string csrf, object body)
    {
        using var request = new HttpRequestMessage(HttpMethod.Put, path) { Content = JsonContent.Create(body) };
        request.Headers.Add("X-CSRF-TOKEN", csrf);
        return await client.SendAsync(request);
    }

    private static async Task<HttpResponseMessage> PatchAsync(HttpClient client, string path, string csrf, object body)
    {
        using var request = new HttpRequestMessage(HttpMethod.Patch, path) { Content = JsonContent.Create(body) };
        request.Headers.Add("X-CSRF-TOKEN", csrf);
        return await client.SendAsync(request);
    }

    private sealed record BootstrapRequest(string Email, string DisplayName, string Password);
    private sealed record CreateInvitationRequest(string Email, string? PreferredLanguage = null);
    private sealed record InvitationOtpRequest(string Email);
    private sealed record InvitationRegistrationRequest(string Email, string Code, string DisplayName, string Password);
    private sealed record LoginRequest(string Email, string Password);
    private sealed record CsrfTokenResponse(string Token);
    private sealed record AuthenticatedUserResponse(Guid Id, string Email, string DisplayName, string Role, string? PreferredLanguage = null);
    private sealed record UpdateUserStatusRequest(bool IsActive);
}

public sealed class FakeEmailSender : IEmailSender
{
    private int blockedDeliveryCount;

    public ConcurrentQueue<EmailMessage> Messages { get; } = new();
    public IEnumerable<EmailMessage> InvitationMessages => Messages.Where(message => message.Subject is "You have been invited to join Dictatia" or "Te han invitado a unirte a Dictatia");
    public IEnumerable<EmailMessage> OtpMessages => Messages.Where(message => message.Subject is "Dictatia verification code" or "Código de verificación de Dictatia");
    public IEnumerable<EmailMessage> PasswordRecoveryMessages => Messages.Where(message => message.Subject is "Dictatia password recovery code" or "Código de recuperación de contraseña de Dictatia");
    public bool FailDelivery { get; set; }
    public bool TimeoutDelivery { get; set; }
    public bool BlockDelivery { get; set; }
    public TaskCompletionSource<bool> DeliveryStarted { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
    public TaskCompletionSource<bool> SecondDeliveryStarted { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
    public TaskCompletionSource<bool> ReleaseDelivery { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

    public async Task SendAsync(EmailMessage message, CancellationToken cancellationToken)
    {
        if (TimeoutDelivery) throw new EmailDeliveryException("smtp_timeout");
        if (FailDelivery) throw new EmailDeliveryException("smtp_delivery_failed");
        if (BlockDelivery)
        {
            var blockedDelivery = Interlocked.Increment(ref blockedDeliveryCount);
            if (blockedDelivery == 1) DeliveryStarted.TrySetResult(true);
            if (blockedDelivery == 2) SecondDeliveryStarted.TrySetResult(true);
            await ReleaseDelivery.Task.WaitAsync(cancellationToken);
        }

        Messages.Enqueue(message);
    }
}
