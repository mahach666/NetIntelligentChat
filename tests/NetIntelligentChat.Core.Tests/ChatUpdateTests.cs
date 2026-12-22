using System;
using System.Threading.Tasks;
using NetIntelligentChat.Core.Host;
using Xunit;

namespace NetIntelligentChat.Core.Tests
{
    public class ChatUpdateTests
    {
        [Fact]
        public async Task Only_the_current_offer_can_be_applied_once()
        {
            int installs = 0;
            using var session = new ChatUpdateSession((manual, token) =>
                Task.FromResult(new ChatUpdate("Ready", "Apply?", ct => Task.FromResult((++installs).ToString()))));
            await session.CheckAsync(false);
            var old = session.Current;
            await session.CheckAsync(true);
            await Assert.ThrowsAsync<InvalidOperationException>(() => session.InstallAsync(old));
            var fresh = session.Current;
            await session.InstallAsync(fresh);
            await Assert.ThrowsAsync<InvalidOperationException>(() => session.InstallAsync(fresh));
            Assert.Equal(1, installs);
            Assert.Equal("1", session.Current.Message);
        }

        [Fact]
        public async Task A_failed_recheck_revokes_the_offer()
        {
            using var session = new ChatUpdateSession((manual, token) => manual
                ? throw new TimeoutException()
                : Task.FromResult(new ChatUpdate("Ready", "Apply?", ct => Task.FromResult("ok"))));
            await session.CheckAsync(false);
            await Assert.ThrowsAsync<TimeoutException>(() => session.CheckAsync(true));
            Assert.Null(session.Current);
            Assert.False(session.Busy);
        }

        [Fact]
        public async Task Concurrent_checks_are_coalesced_and_disposal_cancels_results()
        {
            int calls = 0;
            var pending = new TaskCompletionSource<ChatUpdate>();
            var session = new ChatUpdateSession((manual, token) => { calls++; return pending.Task; });
            var first = session.CheckAsync(true);
            await session.CheckAsync(false);
            Assert.Equal(1, calls);
            session.Dispose();
            pending.SetResult(new ChatUpdate("test"));
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => first);
            Assert.Null(session.Current);
            Assert.Throws<ArgumentException>(() => new ChatUpdate("test", null, ct => Task.FromResult("no")));
        }
    }
}
