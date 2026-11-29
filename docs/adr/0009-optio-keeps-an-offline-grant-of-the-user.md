---
id: 0009
title: Optio keeps an offline grant of the user
status: accepted
date: 2026-11-29
tags: [architecture]
supersedes: []
superseded-by: []
---

# 0009 - Optio keeps an offline grant of the user

## Context

Optio calls a domain service only with a token of the user for that service. It gets that token through a token exchange of the token of Custos ([ADR 0006](0006-optio-is-the-service-of-the-contract.md)). A scheduled query runs at a time that the user set before ([#141](https://github.com/atlashq-gg/custos/issues/141)). The user is then not there, so no token of Custos exists. A service account at a domain service would give Optio more rights than the user has. The standard token exchange of Keycloak 26.8 does not issue offline tokens. A test against Keycloak 26.8.2 refreshed an offline token of the client `optio` with the audience `optio`. Optio then exchanged the refreshed token for a token of a domain service.

## Decision

Optio keeps an offline token of each user who grants it, and uses it only for the scheduled queries of that user.

- The user starts the grant, and logs in to the authorization server through a link of Optio. Optio uses the authorization code flow with PKCE as the client `optio`.
- The grant requests `offline_access`, the audience `optio`, and the read scope and the write scope of each domain service of the configuration.
- Optio refuses a grant of a user who is not the user who asked for the link.
- Optio keeps the offline token encrypted. The key comes from the configuration, not from the database.
- At a run, Optio refreshes the offline token. It exchanges the refreshed token for a token of each domain service, as for a token of Custos. Each domain service still decides the access to its own APIs.
- The user can revoke the grant in Optio, or end the offline session at the authorization server.

## Options considered

| Option | For | Against |
|---|---|---|
| An offline grant of the user, refreshed and exchanged | The run has the rights of the user and no more. The path to a domain service is the token exchange of ADR 0006. | Optio holds a lasting secret of each user. One more login for the user. |
| A service account of Optio at each domain service | No grant of the user. | Optio gets more rights than the user. Each domain service must trust Optio for each user. |
| Custos runs the scheduled query | No secret in Optio. | Custos must run at the time of the run. |
| A refresh for the scope of each service, with no exchange | No exchange at a run. | A second path to a domain service. The test showed that the exchange works. |

## Consequences

- The database of Optio holds the encrypted grants of the users. A dump of the database alone does not give the tokens.
- The operator keeps the key of the grants as a secret. A loss of the key ends each grant, and each user must grant again.
- The client `optio` needs the standard flow, a redirect URI on Optio, and the scopes `offline_access` and `custos:client`.
- A grant ends after the offline session idle time of the authorization server with no use.
- A new domain service in the configuration needs a new grant from each user.

## Log

- 2026-11-29: Created.
