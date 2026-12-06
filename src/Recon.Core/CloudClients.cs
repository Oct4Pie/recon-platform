using Azure.Identity;
using Azure.Messaging.ServiceBus;
using Azure.Storage.Blobs;

namespace Recon.Core;

public static class CloudClients
{
    public static BlobServiceClient Storage(string? localConnection, string? uri) =>
        !string.IsNullOrWhiteSpace(localConnection) ? new(localConnection) :
        new(new Uri(uri ?? throw new InvalidOperationException("Storage:Uri is required.")), new ManagedIdentityCredential(ManagedIdentityId.SystemAssigned));

    public static ServiceBusClient Bus(string? localConnection, string? qualifiedNamespace) =>
        !string.IsNullOrWhiteSpace(localConnection) ? new(localConnection) :
        new(qualifiedNamespace ?? throw new InvalidOperationException("Bus:Namespace is required."),
            new ManagedIdentityCredential(ManagedIdentityId.SystemAssigned));
}
