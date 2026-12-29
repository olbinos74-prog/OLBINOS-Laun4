using System;
using System.Collections.Generic;
using System.Text.Json;

namespace OLBINOS.Laun4.Services
{
    /// <summary>
    /// Reads dependency declarations from Fabric and Quilt JSON metadata.
    /// Unsupported structures are rejected rather than silently treated as valid.
    /// </summary>
    public static class ModDependencyMetadataReader
    {
        public static ModJarMetadata ReadFabric(JsonElement root)
        {
            if (root.ValueKind != JsonValueKind.Object)
                throw new FormatException("Fabric metadata root must be a JSON object.");

            string modId = GetRequiredString(root, "id");
            string modVersion = GetOptionalString(root, "version");
            List<ModDependencyMetadata> dependencies = new List<ModDependencyMetadata>();

            ReadFabricDependencyMap(root, "depends", modId, ModDependencyKind.Required, dependencies);
            ReadFabricDependencyMap(root, "recommends", modId, ModDependencyKind.Recommended, dependencies);
            ReadFabricDependencyMap(root, "suggests", modId, ModDependencyKind.Suggested, dependencies);
            ReadFabricDependencyMap(root, "conflicts", modId, ModDependencyKind.Conflicts, dependencies);
            ReadFabricDependencyMap(root, "breaks", modId, ModDependencyKind.Breaks, dependencies);

            return new ModJarMetadata
            {
                Format = ModMetadataFormat.Fabric,
                Mods = new[]
                {
                    new ModDeclarationMetadata
                    {
                        ModId = modId,
                        ModVersion = modVersion,
                        Dependencies = dependencies
                    }
                }
            };
        }

        public static ModJarMetadata ReadQuilt(JsonElement root)
        {
            if (root.ValueKind != JsonValueKind.Object ||
                !root.TryGetProperty("quilt_loader", out JsonElement loader) ||
                loader.ValueKind != JsonValueKind.Object)
            {
                throw new FormatException("Quilt metadata must contain a quilt_loader object.");
            }

            string modId = GetRequiredString(loader, "id");
            string modVersion = GetOptionalString(loader, "version");
            List<ModDependencyMetadata> dependencies = new List<ModDependencyMetadata>();

            ReadQuiltDependencyList(loader, "depends", modId, ModDependencyKind.Required, dependencies);
            ReadQuiltDependencyList(loader, "breaks", modId, ModDependencyKind.Breaks, dependencies);

            return new ModJarMetadata
            {
                Format = ModMetadataFormat.Quilt,
                Mods = new[]
                {
                    new ModDeclarationMetadata
                    {
                        ModId = modId,
                        ModVersion = modVersion,
                        Dependencies = dependencies
                    }
                }
            };
        }

        private static void ReadFabricDependencyMap(
            JsonElement root,
            string property,
            string ownerModId,
            ModDependencyKind kind,
            List<ModDependencyMetadata> destination)
        {
            if (!root.TryGetProperty(property, out JsonElement map))
                return;

            if (map.ValueKind != JsonValueKind.Object)
                throw new FormatException("Fabric '" + property + "' must be a JSON object.");

            foreach (JsonProperty dependency in map.EnumerateObject())
            {
                if (dependency.Value.ValueKind != JsonValueKind.String &&
                    dependency.Value.ValueKind != JsonValueKind.Array)
                {
                    throw new FormatException(
                        "Fabric dependency '" + dependency.Name + "' has an unsupported version requirement.");
                }

                if (dependency.Value.ValueKind == JsonValueKind.Array)
                {
                    foreach (JsonElement range in dependency.Value.EnumerateArray())
                    {
                        if (range.ValueKind != JsonValueKind.String)
                            throw new FormatException(
                                "Fabric dependency range arrays must contain only strings.");
                    }
                }

                destination.Add(new ModDependencyMetadata
                {
                    OwnerModId = ownerModId,
                    ModId = dependency.Name,
                    VersionRequirement = dependency.Value.ValueKind == JsonValueKind.String
                        ? dependency.Value.GetString() ?? ""
                        : dependency.Value.GetRawText(),
                    Kind = kind
                });
            }
        }

        private static void ReadQuiltDependencyList(
            JsonElement loader,
            string property,
            string ownerModId,
            ModDependencyKind kind,
            List<ModDependencyMetadata> destination)
        {
            if (!loader.TryGetProperty(property, out JsonElement list))
                return;

            if (list.ValueKind != JsonValueKind.Array)
                throw new FormatException("Quilt '" + property + "' must be a JSON array.");

            foreach (JsonElement dependency in list.EnumerateArray())
            {
                if (dependency.ValueKind == JsonValueKind.String)
                {
                    destination.Add(new ModDependencyMetadata
                    {
                        OwnerModId = ownerModId,
                        ModId = dependency.GetString() ?? "",
                        Kind = kind
                    });
                    continue;
                }

                if (dependency.ValueKind != JsonValueKind.Object)
                    throw new FormatException("Quilt dependency entries must be strings or objects.");

                if (dependency.TryGetProperty("unless", out _))
                {
                    throw new NotSupportedException(
                        "Quilt conditional 'unless' dependencies are not evaluated yet.");
                }

                string targetModId = GetRequiredString(dependency, "id");
                string versionRequirement = GetOptionalRawStringOrArray(dependency, "versions");
                bool optional = GetOptionalBoolean(dependency, "optional");
                string reason = GetOptionalString(dependency, "reason");

                destination.Add(new ModDependencyMetadata
                {
                    OwnerModId = ownerModId,
                    ModId = targetModId,
                    VersionRequirement = versionRequirement,
                    Kind = optional && kind == ModDependencyKind.Required
                        ? ModDependencyKind.Optional
                        : kind,
                    IsOptional = optional,
                    Reason = reason
                });
            }
        }

        private static string GetRequiredString(JsonElement element, string property)
        {
            string value = GetOptionalString(element, property);
            if (string.IsNullOrWhiteSpace(value))
                throw new FormatException("Required metadata field '" + property + "' is missing or invalid.");
            return value;
        }

        private static string GetOptionalString(JsonElement element, string property)
        {
            return element.ValueKind == JsonValueKind.Object &&
                element.TryGetProperty(property, out JsonElement value) &&
                value.ValueKind == JsonValueKind.String
                    ? value.GetString() ?? ""
                    : "";
        }

        private static string GetOptionalRawStringOrArray(JsonElement element, string property)
        {
            if (!element.TryGetProperty(property, out JsonElement value))
                return "";

            if (value.ValueKind == JsonValueKind.String)
                return value.GetString() ?? "";

            if (value.ValueKind == JsonValueKind.Array)
            {
                foreach (JsonElement range in value.EnumerateArray())
                {
                    if (range.ValueKind != JsonValueKind.String)
                        throw new FormatException(
                            "Quilt version range arrays must contain only strings.");
                }

                return value.GetRawText();
            }

            throw new FormatException("Quilt '" + property + "' must be a string or an array of strings.");
        }

        private static bool GetOptionalBoolean(JsonElement element, string property)
        {
            if (!element.TryGetProperty(property, out JsonElement value))
                return false;

            if (value.ValueKind != JsonValueKind.True && value.ValueKind != JsonValueKind.False)
                throw new FormatException("Quilt '" + property + "' must be a boolean.");

            return value.GetBoolean();
        }
    }
}
