---
id: 0010
title: Custos for Windows through the Microsoft Store
status: accepted
date: 2026-12-02
tags: [architecture]
supersedes: []
superseded-by: []
---

# 0010 - Custos for Windows through the Microsoft Store

## Context

The Windows installer of Custos is not signed. SmartScreen shows "Windows protected your PC", and Smart App Control blocks the installer ([#16](https://github.com/atlashq-gg/custos/issues/16), [#28](https://github.com/atlashq-gg/custos/issues/28)). A signature needs a certificate from a certificate authority that Windows trusts. Each path to such a certificate has a cost or a condition that the project cannot meet now. SignPath Foundation signs free of charge, but only when all components have an open-source license, and the icons are under CC BY-NC 4.0. Azure Artifact Signing accepts individuals only in the USA and Canada, and organizations only in the USA, Canada, the EU, and the UK. A commercial certificate costs money each year, and its key must stay in a hardware module, which makes signing in CI difficult. The Microsoft Store accepts an MSIX package without a signature from an individual developer account with no fee, and Microsoft signs the package at certification.

## Decision

Custos for Windows goes to users through the Microsoft Store, as an MSIX package that Microsoft signs.

- The tag of a release builds the MSIX package, and CI submits it to the public listing of the Store. A pre-release does not go to the Store.
- The version of the package is `(X+1).Y.Z.0` for the version `X.Y.Z` of Custos. The Store refuses 0 in the first part, and reserves the fourth part. The offset stays after Custos 1.0, because a Store version must never go down.
- The GitHub release keeps the NSIS installer, without a signature, for users who do not use the Store.
- Partner Center holds the identity of the package. CI gets it from repository variables, and the credentials of the Store from the secrets of a GitHub environment.

## Options considered

| Option | For | Against |
|---|---|---|
| Microsoft Store MSIX | No fee, no certificate. Microsoft signs. The Store updates the application. | Certification of each submission. A Partner Center account. Microsoft decides the listing. |
| SignPath Foundation | No fee. Signs the NSIS installer. | Needs new icons under an open-source license. The publisher is "SignPath Foundation". Manual approval of each release. |
| Azure Artifact Signing | Signs each file through `bundle.windows.signCommand`. | USD 9.99 each month. No eligible identity. |
| Commercial certificate | Signs each file. | Yearly cost. The key in a hardware module makes CI signing difficult. |

## Consequences

- Users of the Store get a signed package and updates from the Store.
- Microsoft certification can delay or refuse a release in the Store. The NSIS installer on GitHub is not affected.
- The package must obey the Store policies. Its manifest needs the restricted capabilities `runFullTrust` and `unvirtualizedResources`, with a reason in each submission.
- The Maintainer keeps the Partner Center account, the app registration in Microsoft Entra, and its secret.
- If a certificate path becomes possible later, a new ADR can add a signature to the NSIS installer.

## Log

- 2026-12-02: Created.
