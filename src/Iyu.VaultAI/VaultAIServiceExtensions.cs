using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;

namespace Iyu.VaultAI;

public static class VaultAIServiceExtensions
{
    public static IServiceCollection AddVaultAIReports(
        this IServiceCollection services, IConfiguration configuration)
    {
        var section = configuration.GetSection("VaultAI");
        VaultAIRegistration.AddSettings(services, section);

        // "VaultAI" 섹션 미구성(Url 부재) 시 전체 기능 비활성 —
        // VaultAIClient 생성자가 절대 URI를 요구하므로 등록 자체를 생략한다.
        if (string.IsNullOrWhiteSpace(section[nameof(VaultAISettings.Url)]))
            return services;

        // The module's routes are held to an authorization policy (VaultAISettings.AuthorizationPolicy) by UseVaultAIReports; the
        // embed's token client is shared with the folder chatbot engine (either may be added alone).
        VaultAIRegistration.AddConnection(services);
        services.AddSingleton<IVaultAIClient, VaultAIClient>();
        services.AddHostedService<ReportSchedulerService>();
        services.AddDirectoryBrowser();   // {BasePath}-files 디렉터리 브라우징 지원
        return services;
    }
}
