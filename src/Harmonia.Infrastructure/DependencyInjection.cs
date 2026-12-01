using CSnakes.Runtime;
using Harmonia.Application.Abstractions;
using Harmonia.Domain.Analyses;
using Harmonia.Infrastructure.Messaging;
using Harmonia.Infrastructure.Persistence;
using Harmonia.Infrastructure.Python;
using Harmonia.Infrastructure.Storage;
using Harmonia.Infrastructure.Workers;
using Microsoft.Extensions.DependencyInjection;

namespace Harmonia.Infrastructure;

public static class DependencyInjection
{
    /// <param name="pythonVirtualEnvironment">Venv folder; defaults to <c>python/.venv</c> next to the app.</param>
    public static IServiceCollection AddHarmoniaInfrastructure(this IServiceCollection services, string? pythonVirtualEnvironment = null)
    {
        // Downloads a standalone CPython on first run, creates a venv and installs
        // python/requirements.txt. In Docker this happens at build time (--warmup).
        var pythonHome = Path.Join(AppContext.BaseDirectory, "python");
        services
            .WithPython()
            .WithHome(pythonHome)
            .FromRedistributable("3.12")
            .WithVirtualEnvironment(pythonVirtualEnvironment ?? Path.Join(pythonHome, ".venv"))
            .WithPipInstaller();

        services.AddSingleton<IMusicAnalyzer, PythonMusicAnalyzer>();
        services.AddSingleton<IAnalysisRepository, InMemoryAnalysisRepository>();
        services.AddSingleton<IAudioStorage, TempFileAudioStorage>();
        services.AddSingleton<IAnalysisBacklog, ChannelAnalysisBacklog>();
        services.AddSingleton<IAnalysisCancellation, AnalysisCancellationRegistry>();
        services.AddSingleton<AnalysisUpdatesBroadcaster>();
        services.AddSingleton<IDomainEventPublisher>(sp => sp.GetRequiredService<AnalysisUpdatesBroadcaster>());
        services.AddSingleton<IAnalysisUpdates>(sp => sp.GetRequiredService<AnalysisUpdatesBroadcaster>());

        services.AddHostedService<AnalysisWorker>();
        services.AddHostedService<RetentionWorker>();
        return services;
    }
}
