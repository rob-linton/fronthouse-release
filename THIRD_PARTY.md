# Third-party material

The [MIT licence](LICENSE) covers the first-party FrontHouse code by Rob Linton. Third-party files retain their own terms and attribution.

## OWASP Core Rule Set

[FrontHouseClient/owasp-crs](FrontHouseClient/owasp-crs/) contains the OWASP Core Rule Set (CRS) 4.14.0. The [configuration header](FrontHouseClient/owasp-crs/crs-setup.conf) and [upstream documentation](FrontHouseClient/owasp-crs/docs/README.md#license) identify the copyright holders.

- Copyright (c) 2006-2020 Trustwave and contributors. All rights reserved.
- Copyright (c) 2021-2025 CRS project. All rights reserved.

The rules are distributed under the [Apache License, Version 2.0](FrontHouseClient/owasp-crs/LICENSE). The copy originally stored at that path was an archive of files already in the tree. The licence text replaces that archive. The [upstream change log](FrontHouseClient/owasp-crs/docs/CHANGES.md) and [contributors](FrontHouseClient/owasp-crs/docs/CONTRIBUTORS.md) remain with the rules.

## ModSecurity configuration

[FrontHouseClient/modsecurity.d](FrontHouseClient/modsecurity.d/) contains the four text files from the original ModSecurity configuration archive, including a Unicode mapping table. The [configuration](FrontHouseClient/modsecurity.d/modsecurity.conf) cites the upstream [ModSecurity recommended configuration](https://github.com/owasp-modsecurity/ModSecurity/blob/v3/master/modsecurity.conf-recommended). These files are retained for reference. The original archive also linked to a machine-specific CRS directory. That link is omitted. The [expanded CRS tree](FrontHouseClient/owasp-crs/) is a sibling directory. The archive did not include a separate version or licence file. Check the upstream distribution for the terms and exact versions you use.

## Dependencies

Cargo, NuGet and Flutter packages and container images are maintained separately. See the [Rust manifest](fh-client/Cargo.toml), the individual .NET project files and the [Flutter manifest](fh-admin/pubspec.yaml) for dependencies. The root licence does not relicense them.
