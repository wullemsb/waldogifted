using Azure.Core;
using Azure.Identity;

namespace WaldoGifted.Agents;

public static class WaldoCredentials
{
    /// <summary>
    /// Managed identity in Azure (Container Apps, Foundry hosted agents); developer credentials (Azure CLI, azd,
    /// Visual Studio) on a laptop. Skipping managed identity locally avoids slow IMDS probes that can fail the chain.
    /// </summary>
    public static TokenCredential Create()
    {
        bool runningInAzure = new[] { "IDENTITY_ENDPOINT", "MSI_ENDPOINT", "AZURE_CLIENT_ID", "CONTAINER_APP_NAME", "FOUNDRY_PROJECT_ENDPOINT" }
            .Any(name => !string.IsNullOrEmpty(Environment.GetEnvironmentVariable(name)));

        return new DefaultAzureCredential(new DefaultAzureCredentialOptions
        {
            ExcludeManagedIdentityCredential = !runningInAzure,
            ExcludeWorkloadIdentityCredential = !runningInAzure
        });
    }
}
