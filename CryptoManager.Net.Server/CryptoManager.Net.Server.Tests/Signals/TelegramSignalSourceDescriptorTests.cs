using CryptoManager.Net.Server.Tests.TestUtilities;
using CryptoManager.Net.Signals;
using Microsoft.Extensions.Configuration;
using NUnit.Framework;

namespace CryptoManager.Net.Server.Tests.Signals
{
    /// <summary>Coverage for TG-1's TelegramSignalSourceDescriptor: ValidateConfig (structural, no network),
    /// TestConnectionAsync (against FakeTelegramBotApiClient - no real network access), and ConflictsWith
    /// (duplicate detection, plugged into SignalSourcesController - see SignalSourcesControllerTests for the
    /// end-to-end version of these same scenarios).</summary>
    public class TelegramSignalSourceDescriptorTests
    {
        private const string ValidOwnToken = "123456789:AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA";

        private static TelegramSignalSourceDescriptor CreateDescriptor(FakeTelegramBotApiClient? apiClient = null, string? systemBotToken = null)
        {
            var configuration = systemBotToken == null
                ? new ConfigurationBuilder().Build()
                : new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?> { ["Telegram:BotToken"] = systemBotToken }).Build();
            return new TelegramSignalSourceDescriptor(configuration, apiClient ?? new FakeTelegramBotApiClient());
        }

        private static Dictionary<string, string> Config(string mode = "SystemBot", string? token = null, string? chatId = null)
        {
            var config = new Dictionary<string, string> { ["BotTokenMode"] = mode };
            if (token != null) config["BotToken"] = token;
            if (chatId != null) config["ChatId"] = chatId;
            return config;
        }

        [Test]
        public void ValidateConfig_MissingBotTokenMode_Invalid()
        {
            var (valid, error) = CreateDescriptor().ValidateConfig(new Dictionary<string, string>());
            Assert.That(valid, Is.False);
            Assert.That(error, Does.Contain("BotTokenMode"));
        }

        [Test]
        public void ValidateConfig_UnknownBotTokenMode_Invalid()
        {
            var (valid, _) = CreateDescriptor().ValidateConfig(Config(mode: "SomethingElse"));
            Assert.That(valid, Is.False);
        }

        [Test]
        public void ValidateConfig_SystemBot_NoTokenNeeded_Valid()
        {
            var (valid, _) = CreateDescriptor().ValidateConfig(Config(mode: "SystemBot"));
            Assert.That(valid, Is.True);
        }

        [Test]
        public void ValidateConfig_OwnBot_MissingToken_Invalid()
        {
            var (valid, error) = CreateDescriptor().ValidateConfig(Config(mode: "OwnBot"));
            Assert.That(valid, Is.False);
            Assert.That(error, Does.Contain("BotToken"));
        }

        [Test]
        public void ValidateConfig_OwnBot_MalformedToken_Invalid()
        {
            var (valid, _) = CreateDescriptor().ValidateConfig(Config(mode: "OwnBot", token: "not-a-real-token"));
            Assert.That(valid, Is.False);
        }

        [Test]
        public void ValidateConfig_OwnBot_WellFormedToken_Valid()
        {
            var (valid, _) = CreateDescriptor().ValidateConfig(Config(mode: "OwnBot", token: ValidOwnToken));
            Assert.That(valid, Is.True);
        }

        [Test]
        public void ValidateConfig_ChatIdNotAnInteger_Invalid()
        {
            var (valid, error) = CreateDescriptor().ValidateConfig(Config(chatId: "not-a-number"));
            Assert.That(valid, Is.False);
            Assert.That(error, Does.Contain("ChatId"));
        }

        [Test]
        public void ValidateConfig_ChatIdEmpty_ValidRegardlessOfWizardState()
        {
            var (valid, _) = CreateDescriptor().ValidateConfig(Config(chatId: ""));
            Assert.That(valid, Is.True);
        }

        [Test]
        public async Task TestConnectionAsync_OwnBot_UsesTheSuppliedTokenNotTheSystemOne()
        {
            var apiClient = new FakeTelegramBotApiClient { MeResult = new(true, new TelegramBotInfo(1, "bot"), null) };
            var descriptor = CreateDescriptor(apiClient, systemBotToken: "system-token");

            await descriptor.TestConnectionAsync(Config(mode: "OwnBot", token: ValidOwnToken), CancellationToken.None);

            Assert.That(apiClient.RequestedTokens, Is.EqualTo(new[] { ValidOwnToken }));
        }

        [Test]
        public async Task TestConnectionAsync_SystemBot_UsesTheConfiguredSystemToken()
        {
            var apiClient = new FakeTelegramBotApiClient { MeResult = new(true, new TelegramBotInfo(1, "bot"), null) };
            var descriptor = CreateDescriptor(apiClient, systemBotToken: "system-token");

            await descriptor.TestConnectionAsync(Config(mode: "SystemBot"), CancellationToken.None);

            Assert.That(apiClient.RequestedTokens, Is.EqualTo(new[] { "system-token" }));
        }

        // No test for "SystemBot with genuinely no token anywhere" - TelegramSystemBotTokenResolver falls
        // back to the real CRYPTOMANAGER_TELEGRAM_DEV_APIKEY process env var whenever config has nothing,
        // which a unit test can't deterministically blank out without mutating global process state (unsafe
        // under parallel test execution). The early-return branch itself
        // (TelegramSignalSourceDescriptor.TestConnectionAsync's "string.IsNullOrEmpty(token)" check) is
        // simple enough that SystemBot-with-a-configured-token coverage above exercises the same code path
        // minus that one guard.

        [Test]
        public async Task TestConnectionAsync_GetMeFails_ReturnsTokenInvalidError()
        {
            var apiClient = new FakeTelegramBotApiClient { MeResult = new(false, null, "Unauthorized") };
            var descriptor = CreateDescriptor(apiClient);

            var (success, error) = await descriptor.TestConnectionAsync(Config(mode: "OwnBot", token: ValidOwnToken), CancellationToken.None);

            Assert.That(success, Is.False);
            Assert.That(error, Does.Contain("Unauthorized"));
        }

        [Test]
        public async Task TestConnectionAsync_ChatIdEmpty_SucceedsOnceTokenIsValid()
        {
            var apiClient = new FakeTelegramBotApiClient { MeResult = new(true, new TelegramBotInfo(1, "bot"), null) };
            var descriptor = CreateDescriptor(apiClient);

            var (success, error) = await descriptor.TestConnectionAsync(Config(mode: "OwnBot", token: ValidOwnToken), CancellationToken.None);

            Assert.That(success, Is.True);
            Assert.That(error, Is.Null);
        }

        [Test]
        public async Task TestConnectionAsync_Channel_BotNotAdmin_ReturnsPreciseGermanError()
        {
            var apiClient = new FakeTelegramBotApiClient
            {
                MeResult = new(true, new TelegramBotInfo(1, "bot"), null),
                ChatResult = new(true, new TelegramChatInfo(-100123, "channel", "My Channel", null), null),
                ChatMemberResult = new(true, new TelegramChatMemberInfo("member"), null)
            };
            var descriptor = CreateDescriptor(apiClient);

            var (success, error) = await descriptor.TestConnectionAsync(Config(mode: "OwnBot", token: ValidOwnToken, chatId: "-100123"), CancellationToken.None);

            Assert.That(success, Is.False);
            Assert.That(error, Is.EqualTo("Bot ist nicht Admin des Kanals"));
        }

        [TestCase("administrator")]
        [TestCase("creator")]
        public async Task TestConnectionAsync_Channel_BotIsAdminOrCreator_Succeeds(string status)
        {
            var apiClient = new FakeTelegramBotApiClient
            {
                MeResult = new(true, new TelegramBotInfo(1, "bot"), null),
                ChatResult = new(true, new TelegramChatInfo(-100123, "channel", "My Channel", null), null),
                ChatMemberResult = new(true, new TelegramChatMemberInfo(status), null)
            };
            var descriptor = CreateDescriptor(apiClient);

            var (success, _) = await descriptor.TestConnectionAsync(Config(mode: "OwnBot", token: ValidOwnToken, chatId: "-100123"), CancellationToken.None);

            Assert.That(success, Is.True);
        }

        [TestCase("left")]
        [TestCase("kicked")]
        public async Task TestConnectionAsync_Group_BotNotAMember_ReturnsPreciseGermanError(string status)
        {
            var apiClient = new FakeTelegramBotApiClient
            {
                MeResult = new(true, new TelegramBotInfo(1, "bot"), null),
                ChatResult = new(true, new TelegramChatInfo(-100456, "supergroup", "My Group", null), null),
                ChatMemberResult = new(true, new TelegramChatMemberInfo(status), null)
            };
            var descriptor = CreateDescriptor(apiClient);

            var (success, error) = await descriptor.TestConnectionAsync(Config(mode: "OwnBot", token: ValidOwnToken, chatId: "-100456"), CancellationToken.None);

            Assert.That(success, Is.False);
            Assert.That(error, Is.EqualTo("Bot ist kein Mitglied der Gruppe"));
        }

        [Test]
        public async Task TestConnectionAsync_Group_BotIsPlainMember_SucceedsWithoutRequiringAdmin()
        {
            var apiClient = new FakeTelegramBotApiClient
            {
                MeResult = new(true, new TelegramBotInfo(1, "bot"), null),
                ChatResult = new(true, new TelegramChatInfo(-100456, "group", "My Group", null), null),
                ChatMemberResult = new(true, new TelegramChatMemberInfo("member"), null)
            };
            var descriptor = CreateDescriptor(apiClient);

            var (success, _) = await descriptor.TestConnectionAsync(Config(mode: "OwnBot", token: ValidOwnToken, chatId: "-100456"), CancellationToken.None);

            Assert.That(success, Is.True, "a group only needs real membership, not admin status - unlike a channel");
        }

        [Test]
        public async Task TestConnectionAsync_GetChatFails_ReturnsError()
        {
            var apiClient = new FakeTelegramBotApiClient
            {
                MeResult = new(true, new TelegramBotInfo(1, "bot"), null),
                ChatResult = new(false, null, "Chat not found")
            };
            var descriptor = CreateDescriptor(apiClient);

            var (success, error) = await descriptor.TestConnectionAsync(Config(mode: "OwnBot", token: ValidOwnToken, chatId: "-100456"), CancellationToken.None);

            Assert.That(success, Is.False);
            Assert.That(error, Does.Contain("Chat not found"));
        }

        [Test]
        public void ConflictsWith_SameSystemBotAndChatId_Conflicts()
        {
            var descriptor = CreateDescriptor();
            var result = descriptor.ConflictsWith(Config(mode: "SystemBot", chatId: "-100123"), Config(mode: "SystemBot", chatId: "-100123"));
            Assert.That(result, Is.True);
        }

        [Test]
        public void ConflictsWith_SystemBot_DifferentChatId_NoConflict()
        {
            var descriptor = CreateDescriptor();
            var result = descriptor.ConflictsWith(Config(mode: "SystemBot", chatId: "-100123"), Config(mode: "SystemBot", chatId: "-100999"));
            Assert.That(result, Is.False);
        }

        [Test]
        public void ConflictsWith_SameOwnBotTokenAndChatId_Conflicts()
        {
            var descriptor = CreateDescriptor();
            var result = descriptor.ConflictsWith(
                Config(mode: "OwnBot", token: ValidOwnToken, chatId: "-100123"),
                Config(mode: "OwnBot", token: ValidOwnToken, chatId: "-100123"));
            Assert.That(result, Is.True);
        }

        [Test]
        public void ConflictsWith_OwnBot_DifferentToken_SameChatId_NoConflict()
        {
            var descriptor = CreateDescriptor();
            var result = descriptor.ConflictsWith(
                Config(mode: "OwnBot", token: ValidOwnToken, chatId: "-100123"),
                Config(mode: "OwnBot", token: "999999999:BBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBB", chatId: "-100123"));
            Assert.That(result, Is.False);
        }

        [Test]
        public void ConflictsWith_EitherSideMidSetupWithNoChatIdYet_NeverConflicts()
        {
            var descriptor = CreateDescriptor();
            var result = descriptor.ConflictsWith(Config(mode: "SystemBot", chatId: ""), Config(mode: "SystemBot", chatId: "-100123"));
            Assert.That(result, Is.False);
        }

        [Test]
        public void ConflictsWith_DifferentBotTokenMode_SameChatId_NoConflict()
        {
            var descriptor = CreateDescriptor();
            var result = descriptor.ConflictsWith(
                Config(mode: "SystemBot", chatId: "-100123"),
                Config(mode: "OwnBot", token: ValidOwnToken, chatId: "-100123"));
            Assert.That(result, Is.False);
        }
    }
}
