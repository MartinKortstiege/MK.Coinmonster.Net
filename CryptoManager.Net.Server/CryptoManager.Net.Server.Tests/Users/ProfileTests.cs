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
    public class ProfileTests
    {
        private sealed class FakeEmailSender : IEmailSender
        {
            public Task SendAsync(string toEmail, string subject, string htmlBody, CancellationToken ct = default) => Task.CompletedTask;
        }

        private sealed class FakeTelegramNotifier : ITelegramNotifier
        {
            public Task NotifyAsync(string message, CancellationToken ct = default) => Task.CompletedTask;
            public Task NotifyAsync(string message, string chatId, CancellationToken ct = default) => Task.CompletedTask;
        }

        private static UsersController CreateController(TrackerContext dbContext, int userId)
        {
            var configuration = new ConfigurationBuilder().Build();
            var jwtService = new JwtService(configuration);
            var authService = new AuthService(dbContext, jwtService);

            var controller = new UsersController(NullLogger<UsersController>.Instance, configuration, jwtService, authService, new FakeEmailSender(), new FakeTelegramNotifier(), dbContext)
            {
                ControllerContext = new ControllerContext { HttpContext = new DefaultHttpContext() }
            };
            controller.ControllerContext.HttpContext.Items["userId"] = userId;
            return controller;
        }

        private static async Task<User> SeedUserAsync(TrackerContext db, string email = "user@test.com")
        {
            var user = new User { Email = email, Password = "hash", EmailConfirmed = true, CreateTime = DateTime.UtcNow, UpdateTime = DateTime.UtcNow };
            db.Users.Add(user);
            await db.SaveChangesAsync();
            return user;
        }

        [Test]
        public async Task UpdateProfileAsync_SetsUsernameAndAvatarUrl()
        {
            using var db = new TestDbContextFactory(Guid.NewGuid().ToString()).CreateDbContext();
            var user = await SeedUserAsync(db);
            var controller = CreateController(db, user.Id);

            var result = await controller.UpdateProfileAsync(new UpdateProfileRequest { Username = "Martin", AvatarUrl = "https://example.com/a.png" }, CancellationToken.None);

            Assert.That(result.Success, Is.True);
            var updated = await db.Users.SingleAsync(x => x.Id == user.Id);
            Assert.That(updated.Username, Is.EqualTo("Martin"));
            Assert.That(updated.AvatarUrl, Is.EqualTo("https://example.com/a.png"));
        }

        [Test]
        public async Task UpdateProfileAsync_BlankValues_ClearsToNull()
        {
            using var db = new TestDbContextFactory(Guid.NewGuid().ToString()).CreateDbContext();
            var user = await SeedUserAsync(db);
            user.Username = "Old";
            user.AvatarUrl = "https://example.com/old.png";
            await db.SaveChangesAsync();
            var controller = CreateController(db, user.Id);

            var result = await controller.UpdateProfileAsync(new UpdateProfileRequest { Username = "  ", AvatarUrl = "" }, CancellationToken.None);

            Assert.That(result.Success, Is.True);
            var updated = await db.Users.SingleAsync(x => x.Id == user.Id);
            Assert.That(updated.Username, Is.Null);
            Assert.That(updated.AvatarUrl, Is.Null);
        }

        [Test]
        public async Task UpdateNotificationPreferencesAsync_PersistsAllFourFlags()
        {
            using var db = new TestDbContextFactory(Guid.NewGuid().ToString()).CreateDbContext();
            var user = await SeedUserAsync(db);
            var controller = CreateController(db, user.Id);

            var result = await controller.UpdateNotificationPreferencesAsync(new UpdateNotificationPreferencesRequest
            {
                NotifyInfoEmail = true,
                NotifyInfoTelegram = false,
                NotifyAlertEmail = true,
                NotifyAlertTelegram = false
            }, CancellationToken.None);

            Assert.That(result.Success, Is.True);
            var updated = await db.Users.SingleAsync(x => x.Id == user.Id);
            Assert.That(updated.NotifyInfoEmail, Is.True);
            Assert.That(updated.NotifyInfoTelegram, Is.False);
            Assert.That(updated.NotifyAlertEmail, Is.True);
            Assert.That(updated.NotifyAlertTelegram, Is.False);
        }

        [Test]
        public async Task GetUserAsync_ReturnsProfileAndNotificationFields()
        {
            using var db = new TestDbContextFactory(Guid.NewGuid().ToString()).CreateDbContext();
            var user = await SeedUserAsync(db);
            user.Username = "Martin";
            user.AvatarUrl = "https://example.com/a.png";
            user.NotifyAlertTelegram = true;
            await db.SaveChangesAsync();
            var controller = CreateController(db, user.Id);

            var result = await controller.GetUserAsync();

            Assert.That(result.Success, Is.True);
            Assert.That(result.Data!.Username, Is.EqualTo("Martin"));
            Assert.That(result.Data!.AvatarUrl, Is.EqualTo("https://example.com/a.png"));
            Assert.That(result.Data!.NotifyAlertTelegram, Is.True);
        }
    }
}
