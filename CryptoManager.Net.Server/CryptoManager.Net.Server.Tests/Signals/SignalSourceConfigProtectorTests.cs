using CryptoManager.Net.Database.Models;
using CryptoManager.Net.Signals;
using Microsoft.AspNetCore.DataProtection;
using NUnit.Framework;

namespace CryptoManager.Net.Server.Tests.Signals
{
    /// <summary>
    /// Coverage for the encryption/masking/"empty = unchanged" logic SignalSourcesController relies on.
    /// Exercised against a fake descriptor with one secret + one non-secret field rather than the real
    /// Manual/Telegram/TradingView descriptors (none of which declare any ConfigFields yet in ST-1 scope -
    /// their real fields land in later stories, T1/V1) - the protector's logic is descriptor-shape-agnostic,
    /// so this still exercises exactly the code path the controller uses for any current or future type.
    /// </summary>
    public class SignalSourceConfigProtectorTests
    {
        private sealed class FakeDescriptor : ISignalSourceDescriptor
        {
            public SignalSourceType SourceType => SignalSourceType.Manual;
            public string DisplayName => "Fake";
            public IReadOnlyList<SignalSourceConfigField> ConfigFields { get; } =
            [
                new SignalSourceConfigField("apiToken", "API Token", SignalSourceConfigFieldType.Text, true, true),
                new SignalSourceConfigField("chatId", "Chat Id", SignalSourceConfigFieldType.Text, true, false)
            ];

            public (bool Valid, string? Error) ValidateConfig(IReadOnlyDictionary<string, string> config) => (true, null);
            public Task<(bool Success, string? Error)> TestConnectionAsync(IReadOnlyDictionary<string, string> config, CancellationToken ct)
                => Task.FromResult<(bool, string?)>((true, null));
        }

        private static SignalSourceConfigProtector CreateProtector() => new(new EphemeralDataProtectionProvider());

        [Test]
        public void BuildForCreate_SecretField_IsNotStoredAsPlaintext()
        {
            var protector = CreateProtector();
            var descriptor = new FakeDescriptor();

            var configJson = protector.BuildForCreate(descriptor, new Dictionary<string, string> { ["apiToken"] = "super-secret-token", ["chatId"] = "12345" });

            Assert.That(configJson, Does.Not.Contain("super-secret-token"), "the secret value must never appear in plaintext in the persisted ConfigJson");
            Assert.That(configJson, Does.Contain("12345"), "non-secret fields stay plaintext");
        }

        [Test]
        public void BuildForCreate_ThenDecrypt_RoundTripsTheOriginalSecretValue()
        {
            var protector = CreateProtector();
            var descriptor = new FakeDescriptor();

            var configJson = protector.BuildForCreate(descriptor, new Dictionary<string, string> { ["apiToken"] = "super-secret-token", ["chatId"] = "12345" });
            var decrypted = protector.Decrypt(descriptor, configJson);

            Assert.That(decrypted["apiToken"], Is.EqualTo("super-secret-token"));
            Assert.That(decrypted["chatId"], Is.EqualTo("12345"));
        }

        [Test]
        public void Mask_SecretFieldSet_ReturnsPlaceholderNotTheRealValue()
        {
            var protector = CreateProtector();
            var descriptor = new FakeDescriptor();

            var configJson = protector.BuildForCreate(descriptor, new Dictionary<string, string> { ["apiToken"] = "super-secret-token", ["chatId"] = "12345" });
            var masked = protector.Mask(descriptor, configJson);

            Assert.That(masked["apiToken"], Is.Not.EqualTo("super-secret-token"));
            Assert.That(masked["apiToken"], Does.Not.Contain("super-secret-token"));
            Assert.That(masked["apiToken"], Is.Not.Empty, "a set secret should mask to a non-empty placeholder, not disappear");
            Assert.That(masked["chatId"], Is.EqualTo("12345"), "non-secret fields are returned as their real value");
        }

        [Test]
        public void Mask_SecretFieldNeverSet_ReturnsEmptyNotAPlaceholder()
        {
            var protector = CreateProtector();
            var descriptor = new FakeDescriptor();

            var configJson = protector.BuildForCreate(descriptor, new Dictionary<string, string> { ["chatId"] = "12345" }); // apiToken omitted
            var masked = protector.Mask(descriptor, configJson);

            Assert.That(masked["apiToken"], Is.Empty, "an unset secret must be distinguishable from a set one - empty, not the mask placeholder");
        }

        [Test]
        public void BuildForUpdate_EmptySecretValue_KeepsExistingEncryptedValueUnchanged()
        {
            var protector = CreateProtector();
            var descriptor = new FakeDescriptor();

            var original = protector.BuildForCreate(descriptor, new Dictionary<string, string> { ["apiToken"] = "original-secret", ["chatId"] = "111" });

            // Simulates a PUT where the client left the secret field blank (never resent) but changed the
            // non-secret field.
            var updated = protector.BuildForUpdate(descriptor, original, new Dictionary<string, string> { ["apiToken"] = "", ["chatId"] = "222" });
            var decrypted = protector.Decrypt(descriptor, updated);

            Assert.That(decrypted["apiToken"], Is.EqualTo("original-secret"), "empty incoming secret value must preserve the old one, not blank it out");
            Assert.That(decrypted["chatId"], Is.EqualTo("222"), "non-secret fields always take the incoming value");
        }

        [Test]
        public void BuildForUpdate_NonEmptySecretValue_ReplacesTheExistingEncryptedValue()
        {
            var protector = CreateProtector();
            var descriptor = new FakeDescriptor();

            var original = protector.BuildForCreate(descriptor, new Dictionary<string, string> { ["apiToken"] = "original-secret", ["chatId"] = "111" });
            var updated = protector.BuildForUpdate(descriptor, original, new Dictionary<string, string> { ["apiToken"] = "new-secret", ["chatId"] = "111" });
            var decrypted = protector.Decrypt(descriptor, updated);

            Assert.That(decrypted["apiToken"], Is.EqualTo("new-secret"));
        }
    }
}
