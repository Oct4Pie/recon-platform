using Azure.Identity;
using Azure.Messaging.ServiceBus;
using Azure.Storage.Blobs;

namespace Recon.Core;

public static class CloudClients
{
    public static BlobServiceClient Storage(string? localConnection, string? uri, string? clientId = null) =>
        !string.IsNullOrWhiteSpace(localConnection) ? new(localConnection) :
        new(new Uri(uri ?? throw new InvalidOperationException("Storage:Uri is required.")), Credential(clientId));

    public static ServiceBusClient Bus(string? localConnection, string? qualifiedNamespace, string? clientId = null) =>
        !string.IsNullOrWhiteSpace(localConnection) ? new(localConnection) :
        new(qualifiedNamespace ?? throw new InvalidOperationException("Bus:Namespace is required."),
            Credential(clientId));

    private static ManagedIdentityCredential Credential(string? clientId) =>
        new(string.IsNullOrWhiteSpace(clientId) ? ManagedIdentityId.SystemAssigned : ManagedIdentityId.FromUserAssignedClientId(clientId));
}
