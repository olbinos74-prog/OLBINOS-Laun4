using System;
using System.Collections.Generic;
using Tomlyn;
using Tomlyn.Model;

namespace OLBINOS.Laun4.Services
{
    /// <summary>
    /// Reads Forge and NeoForge dependency declarations from TOML metadata.
    /// Unsupported or malformed structures are rejected conservatively.
    /// </summary>
    public static class ForgeModDependencyMetadataReader
    {
        public static ModJarMetadata ReadForge(string toml)
        {
            return Read(toml, ModMetadataFormat.Forge);
        }

        public static ModJarMetadata ReadNeoForge(string toml)
        {
            return Read(toml, ModMetadataFormat.NeoForge);
        }

        private static ModJarMetadata Read(string toml, ModMetadataFormat format)
        {
            if (string.IsNullOrWhiteSpace(toml))
                throw new FormatException("Mod TOML metadata is empty.");

            TomlTable root = Toml.ToModel(toml);
            if (!root.TryGetValue("mods", out object? modsValue) ||
                modsValue is not TomlTableArray modTables ||
                modTables.Count == 0)
            {
                throw new FormatException("Mod TOML metadata must contain at least one [[mods]] declaration.");
            }

            List<ModDeclarationMetadata> declarations = new List<ModDeclarationMetadata>();
            Dictionary<string, List<ModDependencyMetadata>> dependenciesByOwner =
                new Dictionary<string, List<ModDependencyMetadata>>(StringComparer.Ordinal);

            foreach (TomlTable modTable in modTables)
            {
                string modId = GetRequiredString(modTable, "modId");
                string modVersion = GetOptionalString(modTable, "version");

                if (dependenciesByOwner.ContainsKey(modId))
                    throw new FormatException("Duplicate mod declaration '" + modId + "'.");

                dependenciesByOwner.Add(modId, new List<ModDependencyMetadata>());
                declarations.Add(new ModDeclarationMetadata
                {
                    ModId = modId,
                    ModVersion = modVersion
                });
            }

            if (root.TryGetValue("dependencies", out object? dependenciesValue))
            {
                if (dependenciesValue is not TomlTable dependencyOwners)
                    throw new FormatException("TOML 'dependencies' must be a table.");

                foreach (KeyValuePair<string, object?> ownerEntry in dependencyOwners)
                {
                    if (!dependenciesByOwner.TryGetValue(ownerEntry.Key, out List<ModDependencyMetadata>? ownerDependencies))
                        throw new FormatException(
                            "Dependencies are declared for unknown mod '" + ownerEntry.Key + "'.");

                    if (ownerEntry.Value is not TomlTableArray dependencyTables)
                        throw new FormatException(
                            "Dependencies for mod '" + ownerEntry.Key + "' must be an array of tables.");

                    foreach (TomlTable dependencyTable in dependencyTables)
                    {
                        ownerDependencies.Add(ReadDependency(
                            dependencyTable,
                            ownerEntry.Key,
                            format));
                    }
                }
            }

            List<ModDeclarationMetadata> completedDeclarations =
                new List<ModDeclarationMetadata>(declarations.Count);

            foreach (ModDeclarationMetadata declaration in declarations)
            {
                completedDeclarations.Add(new ModDeclarationMetadata
                {
                    ModId = declaration.ModId,
                    ModVersion = declaration.ModVersion,
                    Dependencies = dependenciesByOwner[declaration.ModId].ToArray()
                });
            }

            return new ModJarMetadata
            {
                Format = format,
                Mods = completedDeclarations.ToArray()
            };
        }

        private static ModDependencyMetadata ReadDependency(
            TomlTable dependency,
            string ownerModId,
            ModMetadataFormat format)
        {
            string targetModId = GetRequiredString(dependency, "modId");
            string versionRequirement = GetOptionalString(
                dependency,
                "versionRange",
                format == ModMetadataFormat.NeoForge ? "*" : "");
            string side = GetOptionalString(dependency, "side", "BOTH");
            string ordering = GetOptionalString(dependency, "ordering", "NONE");
            string reason = GetOptionalString(dependency, "reason");

            ModDependencyKind kind;
            bool optional;

            if (format == ModMetadataFormat.Forge)
            {
                bool mandatory = GetOptionalBoolean(dependency, "mandatory", true);
                kind = mandatory ? ModDependencyKind.Required : ModDependencyKind.Optional;
                optional = !mandatory;
            }
            else
            {
                string type = GetOptionalString(dependency, "type", "required");
                switch (type.ToLowerInvariant())
                {
                    case "required":
                        kind = ModDependencyKind.Required;
                        optional = false;
                        break;
                    case "optional":
                        kind = ModDependencyKind.Optional;
                        optional = true;
                        break;
                    case "incompatible":
                        kind = ModDependencyKind.Incompatible;
                        optional = false;
                        break;
                    case "discouraged":
                        kind = ModDependencyKind.Discouraged;
                        optional = false;
                        break;
                    default:
                        throw new FormatException(
                            "Unsupported NeoForge dependency type '" + type + "'.");
                }
            }

            return new ModDependencyMetadata
            {
                OwnerModId = ownerModId,
                ModId = targetModId,
                VersionRequirement = versionRequirement,
                Kind = kind,
                IsOptional = optional,
                Reason = reason,
                Side = side,
                Ordering = ordering
            };
        }

        private static string GetRequiredString(TomlTable table, string key)
        {
            string value = GetOptionalString(table, key);
            if (string.IsNullOrWhiteSpace(value))
                throw new FormatException("Required TOML field '" + key + "' is missing or invalid.");

            return value;
        }

        private static string GetOptionalString(
            TomlTable table,
            string key,
            string defaultValue = "")
        {
            if (!table.TryGetValue(key, out object? value))
                return defaultValue;

            if (value is not string text)
                throw new FormatException("TOML field '" + key + "' must be a string.");

            return text;
        }

        private static bool GetOptionalBoolean(TomlTable table, string key, bool defaultValue)
        {
            if (!table.TryGetValue(key, out object? value))
                return defaultValue;

            if (value is not bool boolean)
                throw new FormatException("TOML field '" + key + "' must be a boolean.");

            return boolean;
        }
    }
}
