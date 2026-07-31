using CryptoManager.Net.ApiModels.Requests;
using CryptoManager.Net.Auth;
using CryptoManager.Net.Controllers;
using CryptoManager.Net.Copytrading;
using CryptoManager.Net.Database;
using CryptoManager.Net.Database.Models;
using CryptoManager.Net.Email;
using CryptoManager.Net.Server.Tests.TestUtilities;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging.Abstractions;
using NUnit.Framework;

namespace CryptoManager.Net.Server.Tests.Users
{
    public class PasswordResetAndConfirmationTests
    {
        private sealed class FakeEmailSender : IEmailSender
        {
            public List<(string To, string Subject, string Body)> Sent { get; } = [];
            public bool ShouldThrow { get; set; }

            public Task SendAsync(string toEmail, string subject, string htmlBody, CancellationToken ct = default)
            {
                if (ShouldThrow)
                    throw new InvalidOperationException("simulated send failure");

                Sent.Add((toEmail, subject, htmlBody));
                return Task.CompletedTask;
            }
        }

        private sealed class FakeTelegramNotifier : ITelegramNotifier
        {
            public List<string> AdminMessages { get; } = [];
            public List<(string ChatId, string Message)> UserMessages { get; } = [];

            public Task NotifyAsync(string message, CancellationToken ct = default)
            {
                AdminMessages.Add(message);
                return Task.CompletedTask;
            }

            public Task NotifyAsync(string message, string chatId, CancellationToken ct = default)
            {
                UserMessages.Add((chatId, message));
                return Task.CompletedTask;
            }
        }

        private static (UsersController Controller, FakeEmailSender EmailSender, FakeTelegramNotifier TelegramNotifier) CreateController(TrackerContext dbContext, bool requireEmailConfirmation = true)
        {
            var configValues = new Dictionary<string, string?>
            {
                ["RegistrationEnabled"] = "true",
                ["AccessTokenLifeTime"] = "15",
                ["RefreshTokenLifeTime"] = "43200",
                ["JwtSecret"] = "test-secret-test-secret-test-secret-1234",
                ["CorsOrigins"] = "https://localhost:1234",
                ["PasswordResetTokenLifeTimeMinutes"] = "60",
                ["EmailConfirmationTokenLifeTimeMinutes"] = "1440",
                ["RequireEmailConfirmation"] = requireEmailConfirmation ? "true" : "false"
            };
            var configuration = new ConfigurationBuilder().AddInMemoryCollection(configValues).Build();
            var jwtService = new JwtService(configuration);
            var authService = new AuthService(dbContext, jwtService);
            var emailSender = new FakeEmailSender();
            var telegramNotifier = new FakeTelegramNotifier();

            var controller = new UsersController(NullLogger<UsersController>.Instance, configuration, jwtService, authService, emailSender, telegramNotifier, dbContext)
            {
                ControllerContext = new ControllerContext { HttpContext = new DefaultHttpContext() }
            };
            return (controller, emailSender, telegramNotifier);
        }

        private static TrackerContext CreateDbContext() => new TestDbContextFactory(Guid.NewGuid().ToString()).CreateDbContext();

        [Test]
        public async Task Register_CreatesUnconfirmedUser_SendsConfirmationEmail_NoJwt()
        {
            using var db = CreateDbContext();
            var (controller, emailSender, _) = CreateController(db);

            var result = await controller.RegisterAsync(new RegisterRequest { Email = "new@test.com", Password = "password1" }, CancellationToken.None);

            Assert.That(result.Success, Is.True);
            Assert.That(result.Data!.Jwt, Is.Null);

            var user = await db.Users.SingleAsync(x => x.Email == "new@test.com");
            Assert.That(user.EmailConfirmed, Is.False);

            Assert.That(emailSender.Sent, Has.Count.EqualTo(1));
            Assert.That(emailSender.Sent[0].To, Is.EqualTo("new@test.com"));

            var token = await db.UserTokens.SingleAsync(x => x.UserId == user.Id && x.Type == UserTokenType.EmailConfirmation);
            Assert.That(token.UsedTime, Is.Null);
        }

        [Test]
        public async Task Register_EmailSendFails_ReturnsConfirmationEmailFailed()
        {
            using var db = CreateDbContext();
            var (controller, emailSender, _) = CreateController(db);
            emailSender.ShouldThrow = true;

            var result = await controller.RegisterAsync(new RegisterRequest { Email = "new@test.com", Password = "password1" }, CancellationToken.None);

            Assert.That(result.Success, Is.False);
            Assert.That(result.Errors.First().Code, Is.EqualTo("-10024"));

            // User row stays so resend-confirmation can recover it - not rolled back.
            Assert.That(await db.Users.SingleOrDefaultAsync(x => x.Email == "new@test.com"), Is.Not.Null);
        }

        [Test]
        public async Task Register_RequireEmailConfirmationDisabled_LogsInImmediatelyNoEmailSent()
        {
            using var db = CreateDbContext();
            var (controller, emailSender, _) = CreateController(db, requireEmailConfirmation: false);

            var result = await controller.RegisterAsync(new RegisterRequest { Email = "direct@test.com", Password = "password1" }, CancellationToken.None);

            Assert.That(result.Success, Is.True);
            Assert.That(result.Data!.Jwt, Is.Not.Null.And.Not.Empty);
            Assert.That(emailSender.Sent, Is.Empty);

            var user = await db.Users.SingleAsync(x => x.Email == "direct@test.com");
            Assert.That(user.EmailConfirmed, Is.True);
            Assert.That(await db.UserTokens.CountAsync(x => x.UserId == user.Id), Is.EqualTo(0));
        }

        [Test]
        public async Task Login_BeforeEmailConfirmed_ReturnsEmailNotConfirmed()
        {
            using var db = CreateDbContext();
            var (controller, _, _) = CreateController(db);

            var hasher = new PasswordHasher<User>();
            var user = new User { Email = "unconfirmed@test.com", CreateTime = DateTime.UtcNow, UpdateTime = DateTime.UtcNow, EmailConfirmed = false };
            user.Password = hasher.HashPassword(user, "password1");
            db.Users.Add(user);
            await db.SaveChangesAsync();

            var result = await controller.LoginAsync(new LoginRequest { Email = "unconfirmed@test.com", Password = "password1" });

            Assert.That(result.Success, Is.False);
            Assert.That(result.Errors.First().Code, Is.EqualTo("-10022"));
        }

        [Test]
        public async Task ConfirmEmail_ValidToken_ConfirmsAndLogsIn()
        {
            using var db = CreateDbContext();
            var (controller, _, _) = CreateController(db);

            var user = new User { Email = "confirm@test.com", CreateTime = DateTime.UtcNow, UpdateTime = DateTime.UtcNow, EmailConfirmed = false };
            db.Users.Add(user);
            await db.SaveChangesAsync();
            var token = new UserToken { UserId = user.Id, Token = "valid-token", Type = UserTokenType.EmailConfirmation, ExpireTime = DateTime.UtcNow.AddHours(1) };
            db.UserTokens.Add(token);
            await db.SaveChangesAsync();

            var result = await controller.ConfirmEmailAsync(new ConfirmEmailRequest { Token = "valid-token" }, CancellationToken.None);

            Assert.That(result.Success, Is.True);
            Assert.That(result.Data!.Jwt, Is.Not.Null.And.Not.Empty);

            var updatedUser = await db.Users.SingleAsync(x => x.Id == user.Id);
            Assert.That(updatedUser.EmailConfirmed, Is.True);
            var updatedToken = await db.UserTokens.SingleAsync(x => x.Id == token.Id);
            Assert.That(updatedToken.UsedTime, Is.Not.Null);
        }

        [TestCase("expired")]
        [TestCase("used")]
        [TestCase("garbage")]
        public async Task ConfirmEmail_InvalidToken_ReturnsInvalidOrExpiredToken(string scenario)
        {
            using var db = CreateDbContext();
            var (controller, _, _) = CreateController(db);

            var user = new User { Email = "confirm2@test.com", CreateTime = DateTime.UtcNow, UpdateTime = DateTime.UtcNow, EmailConfirmed = false };
            db.Users.Add(user);
            await db.SaveChangesAsync();

            var tokenValue = scenario;
            if (scenario != "garbage")
            {
                var token = new UserToken
                {
                    UserId = user.Id,
                    Token = tokenValue,
                    Type = UserTokenType.EmailConfirmation,
                    ExpireTime = scenario == "expired" ? DateTime.UtcNow.AddHours(-1) : DateTime.UtcNow.AddHours(1),
                    UsedTime = scenario == "used" ? DateTime.UtcNow.AddMinutes(-5) : null
                };
                db.UserTokens.Add(token);
                await db.SaveChangesAsync();
            }

            var result = await controller.ConfirmEmailAsync(new ConfirmEmailRequest { Token = tokenValue }, CancellationToken.None);

            Assert.That(result.Success, Is.False);
            Assert.That(result.Errors.First().Code, Is.EqualTo("-10023"));

            var updatedUser = await db.Users.SingleAsync(x => x.Id == user.Id);
            Assert.That(updatedUser.EmailConfirmed, Is.False);
        }

        [Test]
        public async Task ForgotPassword_ExistingUser_CreatesTokenAndSendsEmail()
        {
            using var db = CreateDbContext();
            var (controller, emailSender, telegramNotifier) = CreateController(db);

            var user = new User { Email = "forgot@test.com", CreateTime = DateTime.UtcNow, UpdateTime = DateTime.UtcNow, EmailConfirmed = true };
            db.Users.Add(user);
            await db.SaveChangesAsync();

            var result = await controller.ForgotPasswordAsync(new ForgotPasswordRequest { Email = "forgot@test.com" }, CancellationToken.None);

            Assert.That(result.Success, Is.True);
            Assert.That(emailSender.Sent, Has.Count.EqualTo(1));
            Assert.That(telegramNotifier.UserMessages, Is.Empty); // no TelegramChatId set

            var token = await db.UserTokens.SingleAsync(x => x.UserId == user.Id && x.Type == UserTokenType.PasswordReset);
            Assert.That(token.UsedTime, Is.Null);
        }

        [Test]
        public async Task ForgotPassword_UserWithTelegramChatId_AlsoSendsTelegram()
        {
            using var db = CreateDbContext();
            var (controller, _, telegramNotifier) = CreateController(db);

            var user = new User { Email = "forgot2@test.com", CreateTime = DateTime.UtcNow, UpdateTime = DateTime.UtcNow, EmailConfirmed = true, TelegramChatId = "12345" };
            db.Users.Add(user);
            await db.SaveChangesAsync();

            await controller.ForgotPasswordAsync(new ForgotPasswordRequest { Email = "forgot2@test.com" }, CancellationToken.None);

            Assert.That(telegramNotifier.UserMessages, Has.Count.EqualTo(1));
            Assert.That(telegramNotifier.UserMessages[0].ChatId, Is.EqualTo("12345"));
            Assert.That(telegramNotifier.AdminMessages, Is.Empty); // sent to the user's chat, not the admin's
        }

        [Test]
        public async Task ForgotPassword_UnknownEmail_GenericSuccessNothingCreated()
        {
            using var db = CreateDbContext();
            var (controller, emailSender, _) = CreateController(db);

            var result = await controller.ForgotPasswordAsync(new ForgotPasswordRequest { Email = "doesnotexist@test.com" }, CancellationToken.None);

            Assert.That(result.Success, Is.True); // generic response either way - anti-enumeration
            Assert.That(emailSender.Sent, Is.Empty);
            Assert.That(await db.UserTokens.CountAsync(), Is.EqualTo(0));
        }

        [Test]
        public async Task ResetPassword_ValidToken_UpdatesPasswordAndInvalidatesSessions()
        {
            using var db = CreateDbContext();
            var (controller, _, _) = CreateController(db);

            var hasher = new PasswordHasher<User>();
            var user = new User { Email = "reset@test.com", CreateTime = DateTime.UtcNow, UpdateTime = DateTime.UtcNow, EmailConfirmed = true };
            user.Password = hasher.HashPassword(user, "old-password");
            db.Users.Add(user);
            await db.SaveChangesAsync();

            db.RefreshTokens.Add(new RefreshToken { UserId = user.Id, Token = "session1", ExpireTime = DateTime.UtcNow.AddDays(1) });
            db.RefreshTokens.Add(new RefreshToken { UserId = user.Id, Token = "session2", ExpireTime = DateTime.UtcNow.AddDays(1) });
            var token = new UserToken { UserId = user.Id, Token = "reset-token", Type = UserTokenType.PasswordReset, ExpireTime = DateTime.UtcNow.AddHours(1) };
            db.UserTokens.Add(token);
            await db.SaveChangesAsync();

            var result = await controller.ResetPasswordAsync(new ResetPasswordRequest { Token = "reset-token", NewPassword = "new-password1" }, CancellationToken.None);

            Assert.That(result.Success, Is.True);
            Assert.That(result.Data!.Jwt, Is.Not.Null.And.Not.Empty);

            var updatedUser = await db.Users.SingleAsync(x => x.Id == user.Id);
            Assert.That(hasher.VerifyHashedPassword(updatedUser, updatedUser.Password, "new-password1"), Is.EqualTo(PasswordVerificationResult.Success));
            Assert.That(hasher.VerifyHashedPassword(updatedUser, updatedUser.Password, "old-password"), Is.EqualTo(PasswordVerificationResult.Failed));

            Assert.That(await db.RefreshTokens.CountAsync(x => x.UserId == user.Id), Is.EqualTo(1)); // old 2 removed, 1 new issued by the reset itself
            Assert.That(await db.RefreshTokens.AnyAsync(x => x.Token == "session1" || x.Token == "session2"), Is.False);
        }

        [Test]
        public async Task ResetPassword_ExpiredToken_ReturnsInvalidOrExpiredToken_PasswordUnchanged()
        {
            using var db = CreateDbContext();
            var (controller, _, _) = CreateController(db);

            var hasher = new PasswordHasher<User>();
            var user = new User { Email = "reset2@test.com", CreateTime = DateTime.UtcNow, UpdateTime = DateTime.UtcNow, EmailConfirmed = true };
            user.Password = hasher.HashPassword(user, "old-password");
            db.Users.Add(user);
            await db.SaveChangesAsync();
            db.UserTokens.Add(new UserToken { UserId = user.Id, Token = "expired-token", Type = UserTokenType.PasswordReset, ExpireTime = DateTime.UtcNow.AddHours(-1) });
            await db.SaveChangesAsync();

            var result = await controller.ResetPasswordAsync(new ResetPasswordRequest { Token = "expired-token", NewPassword = "new-password1" }, CancellationToken.None);

            Assert.That(result.Success, Is.False);
            Assert.That(result.Errors.First().Code, Is.EqualTo("-10023"));

            var updatedUser = await db.Users.SingleAsync(x => x.Id == user.Id);
            Assert.That(hasher.VerifyHashedPassword(updatedUser, updatedUser.Password, "old-password"), Is.EqualTo(PasswordVerificationResult.Success));
        }

        [Test]
        public async Task UpdateTelegramChatId_Authenticated_PersistsValue()
        {
            using var db = CreateDbContext();
            var (controller, _, _) = CreateController(db);

            var user = new User { Email = "tg@test.com", CreateTime = DateTime.UtcNow, UpdateTime = DateTime.UtcNow, EmailConfirmed = true };
            db.Users.Add(user);
            await db.SaveChangesAsync();
            controller.ControllerContext.HttpContext.Items["userId"] = user.Id;

            var result = await controller.UpdateTelegramChatIdAsync(new UpdateTelegramChatIdRequest { ChatId = "999888" }, CancellationToken.None);

            Assert.That(result.Success, Is.True);
            var updatedUser = await db.Users.SingleAsync(x => x.Id == user.Id);
            Assert.That(updatedUser.TelegramChatId, Is.EqualTo("999888"));
        }
    }
}
