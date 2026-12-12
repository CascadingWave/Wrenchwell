using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Wrenchwell.Modules.Identity;

namespace Wrenchwell.Hosting;

/// <summary>
/// Run 8 K8-136 F4 (CSE final review; K8-131 "an unsealable key refuses start"): the offline-grant signing key is loaded
/// (or created on first run) when the host STARTS - API, Worker and every host built on AddWrenchwell. A key file that
/// cannot be unsealed or read refuses start: the host never runs with every mobile sign-in, refresh and config answering
/// 500, and the lazily cached first-use exception (OfflineGrantSigner's Lazy, ExecutionAndPublication) can no longer be
/// hit after start, because the key is already loaded. A transient error at start (a file lock) fails the start, and the
/// container's restart policy retries it - never a silent new key (K8-130 fork 3).
/// </summary>
public sealed class OfflineGrantKeyCheck(OfflineGrantSigner signer, ILogger<OfflineGrantKeyCheck> log) : IHostedService
{
    public Task StartAsync(CancellationToken cancellationToken)
    {
        try
        {
            var kid = signer.PublicKey.Kid;
            log.LogInformation("Offline grant signing key loaded (kid {Kid}).", kid);
        }
        catch (Exception e)
        {
            // the exception type only: never a path, key text or message that could carry key material
            log.LogError("The offline grant signing key cannot be loaded ({Error}); the host refuses to start.", e.GetType().Name);
            throw;
        }

        return Task.CompletedTask;
    }

    public Task StopAsync(CancellationToken cancellationToken) => Task.CompletedTask;
}
