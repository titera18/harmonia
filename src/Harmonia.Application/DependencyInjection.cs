using Harmonia.Application.UseCases;
using Microsoft.Extensions.DependencyInjection;

namespace Harmonia.Application;

public static class DependencyInjection
{
    /// <summary>Registers the use cases. <see cref="AnalysisOptions"/> is bound by the host.</summary>
    public static IServiceCollection AddHarmoniaApplication(this IServiceCollection services)
    {
        services.AddSingleton(TimeProvider.System);

        // Use cases are stateless; all their dependencies are singletons.
        services.AddSingleton<SubmitAnalysis>();
        services.AddSingleton<GetAnalysis>();
        services.AddSingleton<WatchAnalysis>();
        services.AddSingleton<CancelAnalysis>();
        services.AddSingleton<RunAnalysis>();
        services.AddSingleton<PurgeExpiredAnalyses>();
        return services;
    }
}
