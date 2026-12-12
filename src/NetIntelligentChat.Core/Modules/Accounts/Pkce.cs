using System;
using System.Security.Cryptography;
using System.Text;

namespace NetIntelligentChat.Core.Accounts
{
    /// <summary>PKCE (RFC 7636) values for an OAuth sign-in: the secret verifier, its S256 challenge and a random state.</summary>
    public sealed class Pkce
    {
        private Pkce(string verifier, string challenge, string state)
        {
            Verifier = verifier;
            Challenge = challenge;
            State = state;
        }

        /// <summary>Secret that stays in the application and is sent only when the code is exchanged.</summary>
        public string Verifier { get; }

        /// <summary>Base64url of SHA-256 of the verifier; sent in the authorization URL.</summary>
        public string Challenge { get; }

        /// <summary>Random value the provider returns unchanged on the callback.</summary>
        public string State { get; }

        public static Pkce Create()
        {
            using (var random = RandomNumberGenerator.Create())
                return Create(random);
        }

        internal static Pkce Create(RandomNumberGenerator random)
        {
            var verifier = Base64Url(RandomBytes(random, 32));
            return new Pkce(verifier, ChallengeOf(verifier), Base64Url(RandomBytes(random, 16)));
        }

        /// <summary>S256 challenge for a verifier.</summary>
        public static string ChallengeOf(string verifier)
        {
            using (var sha = SHA256.Create())
                return Base64Url(sha.ComputeHash(Encoding.ASCII.GetBytes(verifier)));
        }

        public static string Base64Url(byte[] bytes) =>
            Convert.ToBase64String(bytes).TrimEnd('=').Replace('+', '-').Replace('/', '_');

        private static byte[] RandomBytes(RandomNumberGenerator random, int count)
        {
            var bytes = new byte[count];
            random.GetBytes(bytes);
            return bytes;
        }
    }
}
