using System;
using System.Collections.Generic;
using System.Linq;

namespace NetIntelligentChat.Core.Chat
{
    /// <summary>Scrubs secret values (provider keys, the channel secret) from everything that is written to the log.</summary>
    public sealed class SecretRedactor
    {
        public const string Mask = "***";
        private const int MinimumLength = 6;

        private readonly object _gate = new object();
        private readonly HashSet<string> _secrets = new HashSet<string>(StringComparer.Ordinal);

        public void Add(string secret)
        {
            if (string.IsNullOrEmpty(secret) || secret.Length < MinimumLength)
                return;
            lock (_gate)
                _secrets.Add(secret);
        }

        public void AddRange(IEnumerable<string> secrets)
        {
            foreach (var secret in secrets ?? Enumerable.Empty<string>())
                Add(secret);
        }

        public string Redact(string text)
        {
            if (string.IsNullOrEmpty(text))
                return text;
            string[] snapshot;
            lock (_gate)
                snapshot = _secrets.OrderByDescending(s => s.Length).ToArray();
            foreach (var secret in snapshot)
                text = text.Replace(secret, Mask);
            return text;
        }
    }
}
