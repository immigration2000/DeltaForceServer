using System.Security.Cryptography;
using System.Text.Json;
using DeltaForce.Application;
using DeltaForce.Domain;

namespace DeltaForce.Infrastructure;

public sealed record ContainerItemDefinition(string DefinitionId, string LayoutId, string StorageTag);
public sealed record ContainerItemManifest(string InventoryDefinitionVersion, ContainerItemDefinition[] Items);

public sealed class ContainerItemCatalog
{
    public string Version { get; }
    public ContainerItemManifest Manifest { get; }
    public IReadOnlyDictionary<string, ContainerItemDefinition> Items { get; }
    public ContainerItemCatalog(DefinitionCatalog inventory)
    {
        byte[] bytes = File.ReadAllBytes(Path.Combine(AppContext.BaseDirectory, "Definitions", "container-items.v1.json"));
        Manifest = JsonSerializer.Deserialize<ContainerItemManifest>(bytes, ContractJson.Options)!;
        Version = "sha256:" + Convert.ToHexStringLower(SHA256.HashData(bytes));
        if (Manifest.InventoryDefinitionVersion != inventory.Version || Manifest.Items.Any(i =>
            !inventory.Items.ContainsKey(i.DefinitionId) || !inventory.Layouts.ContainsKey(i.LayoutId)
            || !inventory.StorageRules.ContainsKey(i.StorageTag) || inventory.Items[i.DefinitionId].MaxStack != 1))
            throw new InvalidOperationException("Container definitions must match the inventory manifest");
        Items = Manifest.Items.ToDictionary(i => i.DefinitionId, StringComparer.Ordinal);
    }
}
