# FrontHouse security

## Scope

Security fixes target the current main branch. Start with the [local Rust demonstration](README.md) and synthetic requests. Historical gateway code, container manifests and deployment notes record earlier experiments. Review their assumptions before running any service.

## Configuration

- Bind evaluation listeners to loopback. Use an isolated network and endpoints you control. Avoid forwarding real client traffic during a demonstration.
- Keep certificates, private keys, webhook URLs, enrolment credentials and Redis settings outside the checkout and container build context. Supply any needed secrets at runtime. Do not use historical values.
- Traffic samples can contain authentication headers, cookies, query parameters and request bodies. Use generated inputs and keep capture files out of Git.
- Validate the signing chain and host name of every upstream. Rule sets and defaults require review for each deployment. See [third-party notices](THIRD_PARTY.md).

## Report a security issue

Use **Security → Report a vulnerability** on GitHub when it is available. Otherwise contact Rob Linton privately. If you need a private channel, ask for one without describing the issue in public.

Include the revision, affected component and a minimal example using synthetic data. Keep credentials, personal data, captures and private logs out of public issues. Revoke any exposed credential at its issuer.
