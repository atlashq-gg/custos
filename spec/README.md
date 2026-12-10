# Custos specification

Version `v0`. The specification has no minor or patch versions ([04-versioning.md](04-versioning.md)).

This project defines the contract between Custos and a compliant service. Custos and Optio conform to it. A third party can implement a compliant service from these documents alone ([ADR 0006](../docs/adr/0006-optio-is-the-service-of-the-contract.md)).

## Documents

| Document | Content |
|---|---|
| [01-discovery.md](01-discovery.md) | The discovery document that Custos gets from one URL, and the link to the authorization server. |
| [02-authentication.md](02-authentication.md) | The browser login and the access tokens. |
| [03-upload.md](03-upload.md) | The upload of the map data file, the responses, and the upload interval. |
| [04-versioning.md](04-versioning.md) | The contract version and how Custos and a service agree on one. |
| [05-stream.md](05-stream.md) | The optional stream of messages from the service. |
| [06-query.md](06-query.md) | The optional query: a question of the user, the answer on the stream, and the decision before a change. |
| [schemas/](schemas/) | JSON Schemas (draft 2020-12) for the JSON documents. |

## Conventions

- The key words MUST, MUST NOT, SHOULD, and MAY are as in [RFC 2119](https://www.rfc-editor.org/rfc/rfc2119).
- JSON member names use `snake_case`.
- A service MUST use HTTPS. Custos MAY use HTTP only for a host that is `localhost` or a loopback address.
- An error response uses `application/problem+json` ([RFC 9457](https://www.rfc-editor.org/rfc/rfc9457)).
- A service MAY add members to a JSON document. Custos MUST ignore members that it does not know.
- Custos SHOULD send a `User-Agent` header ([RFC 9110](https://www.rfc-editor.org/rfc/rfc9110#name-user-agent)) on each request. The first product of the header is the name and the version of the client, for example `Custos/0.5.0`. The name has at most 32 letters, digits, and `-`, and starts with a letter. The version is a semantic version `MAJOR.MINOR.PATCH`, with an optional pre-release part. A service MAY use the header for its metrics. A service MUST NOT refuse a request because of this header.

## OpenAPI

The specification holds no OpenAPI document. The reference server generates one from its code. Where the two disagree, these documents are the authority. The tests of each implementation validate its JSON documents against [schemas/](schemas/).

## Changes

See [CHANGELOG.md](CHANGELOG.md). While the version is `v0`, the contract can change without notice.
