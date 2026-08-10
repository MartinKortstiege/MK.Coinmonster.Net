using CryptoManager.Net.Database.Models;
using Microsoft.AspNetCore.DataProtection;
using System.Text.Json;

namespace CryptoManager.Net.Signals
{
    /// <summary>Encrypts/decrypts the secret-flagged fields inside a SignalSource's ConfigJson, using
    /// ASP.NET Core's built-in Data Protection API (IDataProtector) - the first at-rest encryption mechanism
    /// in this codebase (confirmed via solution-wide search: UserApiKey.Secret/Pass are plaintext, protected
    /// only by never appearing in a GET response). No new NuGet dependency - Data Protection ships with the
    /// ASP.NET Core shared framework and persists its keyring to local disk per-instance by default, which
    /// is sufficient for this app's single-instance-per-environment deployment model (Local Runtime,
    /// LaptopMK, Azure App Service - see doc/AI/Architecture.md's Deployment section).
    ///
    /// Only the fields an ISignalSourceDescriptor declares IsSecret are ever encrypted - everything else in
    /// ConfigJson stays plaintext. Non-secret fields are always taken verbatim from the caller; secret
    /// fields follow the "empty means unchanged" convention on update (ST-1 acceptance criteria) so the
    /// client never needs to resend an unchanged secret.</summary>
    public class SignalSourceConfigProtector
    {
        private const string Purpose = "SignalSource.Config.v1";
        private const string MaskPlaceholder = "••••••••";

        private readonly IDataProtector _protector;

        public SignalSourceConfigProtector(IDataProtectionProvider provider)
        {
            _protector = provider.CreateProtector(Purpose);
        }

        /// <summary>Builds the ConfigJson to persist for a brand-new source - every declared field is taken
        /// from incoming (missing = empty), secret fields get encrypted before serializing.</summary>
        public string BuildForCreate(ISignalSourceDescriptor descriptor, IReadOnlyDictionary<string, string> incoming)
        {
            var merged = new Dictionary<string, string>();
            foreach (var field in descriptor.ConfigFields)
            {
                var incomingValue = incoming.TryGetValue(field.Key, out var v) ? v : "";
                merged[field.Key] = field.IsSecret && !string.IsNullOrEmpty(incomingValue)
                    ? _protector.Protect(incomingValue)
                    : incomingValue;
            }
            return JsonSerializer.Serialize(merged);
        }

        /// <summary>Builds the updated ConfigJson: non-secret fields always take the incoming value; secret
        /// fields keep their existing encrypted value unchanged when the incoming value is empty, otherwise
        /// get re-encrypted with the new value (never re-encrypts an already-encrypted value).</summary>
        public string BuildForUpdate(ISignalSourceDescriptor descriptor, string existingConfigJson, IReadOnlyDictionary<string, string> incoming)
        {
            var existingRaw = DeserializeRaw(existingConfigJson);

            var merged = new Dictionary<string, string>();
            foreach (var field in descriptor.ConfigFields)
            {
                var incomingValue = incoming.TryGetValue(field.Key, out var v) ? v : "";
                if (field.IsSecret)
                {
                    merged[field.Key] = string.IsNullOrEmpty(incomingValue)
                        ? (existingRaw.TryGetValue(field.Key, out var old) ? old : "")
                        : _protector.Protect(incomingValue);
                }
                else
                {
                    merged[field.Key] = incomingValue;
                }
            }
            return JsonSerializer.Serialize(merged);
        }

        /// <summary>For API responses: secret fields become a fixed mask when a value is set, empty when
        /// never set (so the UI can tell "set" from "not set" without ever seeing ciphertext or plaintext);
        /// non-secret fields are returned as their real stored value.</summary>
        public Dictionary<string, string> Mask(ISignalSourceDescriptor descriptor, string configJson)
        {
            var raw = DeserializeRaw(configJson);
            return descriptor.ConfigFields.ToDictionary(
                f => f.Key,
                f => f.IsSecret
                    ? (raw.TryGetValue(f.Key, out var v) && !string.IsNullOrEmpty(v) ? MaskPlaceholder : "")
                    : (raw.TryGetValue(f.Key, out var v2) ? v2 : ""));
        }

        /// <summary>Decrypts every secret field back to plaintext - for internal use only (e.g. a future
        /// TestConnectionAsync call that needs a real bot token/passphrase to call out with). Never return
        /// this from an API response.</summary>
        public Dictionary<string, string> Decrypt(ISignalSourceDescriptor descriptor, string configJson)
        {
            var raw = DeserializeRaw(configJson);
            return descriptor.ConfigFields.ToDictionary(
                f => f.Key,
                f => f.IsSecret
                    ? (raw.TryGetValue(f.Key, out var v) && !string.IsNullOrEmpty(v) ? _protector.Unprotect(v) : "")
                    : (raw.TryGetValue(f.Key, out var v2) ? v2 : ""));
        }

        private static Dictionary<string, string> DeserializeRaw(string configJson)
            => string.IsNullOrEmpty(configJson) ? [] : JsonSerializer.Deserialize<Dictionary<string, string>>(configJson) ?? [];
    }
}
