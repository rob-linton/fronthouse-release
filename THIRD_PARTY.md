# Third-party material

The [MIT licence](LICENSE) covers the first-party FrontHouse code by Rob Linton. Third-party files retain their own terms and attribution.

## OWASP Core Rule Set

[FrontHouseClient/owasp-crs](FrontHouseClient/owasp-crs/) contains the OWASP Core Rule Set (CRS) 4.14.0. The [configuration header](FrontHouseClient/owasp-crs/crs-setup.conf) and [upstream documentation](FrontHouseClient/owasp-crs/docs/README.md#license) identify the copyright holders.

- Copyright (c) 2006-2020 Trustwave and contributors. All rights reserved.
- Copyright (c) 2021-2025 CRS project. All rights reserved.

The rules are distributed under the [Apache License, Version 2.0](FrontHouseClient/owasp-crs/LICENSE). The copy originally stored at that path was an archive of files already in the tree. The licence text replaces that archive. The [upstream change log](FrontHouseClient/owasp-crs/docs/CHANGES.md) and [contributors](FrontHouseClient/owasp-crs/docs/CONTRIBUTORS.md) remain with the rules. FrontHouse changed one link in the [contribution guide](FrontHouseClient/owasp-crs/docs/CONTRIBUTING.md) to the [upstream approved tags list](https://github.com/coreruleset/coreruleset/blob/v4.14.0/util/APPROVED_TAGS) because the utility directory is absent from the archive.

## ModSecurity configuration

[FrontHouseClient/modsecurity.d](FrontHouseClient/modsecurity.d/) holds four reference files extracted from the original archive. Both the [OWASP ModSecurity CRS Docker project](https://github.com/coreruleset/modsecurity-crs-docker/blob/6ffdc4834217f33621520b1d67f1aa306f26f3d1/LICENSE) and [OWASP ModSecurity](https://github.com/owasp-modsecurity/ModSecurity/blob/v3.0.14/LICENSE) use the [Apache License, Version 2.0](FrontHouseClient/owasp-crs/LICENSE).

The archive did not record the original image digest. The following comparison uses [Docker revision 6ffdc48 from 14 May 2025](https://github.com/coreruleset/modsecurity-crs-docker/tree/6ffdc4834217f33621520b1d67f1aa306f26f3d1/src/etc/modsecurity.d). Its [build defaults](https://github.com/coreruleset/modsecurity-crs-docker/blob/6ffdc4834217f33621520b1d67f1aa306f26f3d1/docker-bake.hcl) specify ModSecurity 3.0.14 and CRS 4.14.0. These matches establish the file contents, while the exact image used remains unknown.

| File | Comparison with upstream |
| --- | --- |
| [modsecurity.conf](FrontHouseClient/modsecurity.d/modsecurity.conf) | The template with all 34 variables replaced by the [Nginx image defaults](https://github.com/coreruleset/modsecurity-crs-docker/blob/6ffdc4834217f33621520b1d67f1aa306f26f3d1/nginx/Dockerfile). |
| [setup.conf](FrontHouseClient/modsecurity.d/setup.conf) | Three plugin include lines are enabled. |
| [modsecurity-override.conf](FrontHouseClient/modsecurity.d/modsecurity-override.conf) | Byte-identical to the Docker project's override file. |
| [unicode.mapping](FrontHouseClient/modsecurity.d/unicode.mapping) | Byte-identical to the [ModSecurity 3.0.14 Unicode table](https://github.com/owasp-modsecurity/ModSecurity/blob/v3.0.14/unicode.mapping). |

The two adapted files also carry change notices. The archive's machine-specific CRS symlink is omitted. The [expanded CRS tree](FrontHouseClient/owasp-crs/) is a sibling directory. The Compose example references an external image whose contents may change with the tag.

## Dependencies

Cargo, NuGet and Flutter packages and container images are maintained separately. See the [Rust manifest](fh-client/Cargo.toml), the individual .NET project files and the [Flutter manifest](fh-admin/pubspec.yaml) for dependencies. The root licence does not relicense them.
