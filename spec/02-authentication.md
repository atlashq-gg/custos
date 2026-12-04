# Authentication

Custos is a public OAuth 2.0 client on the computer of the user ([RFC 8252](https://www.rfc-editor.org/rfc/rfc8252)). It has no client secret. A service decides how the user logs in. Custos only opens a URL in the browser and gets tokens back.

## Login

Custos starts a login when it has no token, or when its token stops working (see [Challenge](#challenge)).

1. Custos makes a PKCE code verifier and an S256 code challenge ([RFC 7636](https://www.rfc-editor.org/rfc/rfc7636)), and a random `state`.
2. Custos opens the `authorization_endpoint` of the authorization server ([01-discovery.md](01-discovery.md#authorization-server)) in the default browser, with these parameters:
   - `response_type=code`
   - `client_id` from the discovery document
   - `redirect_uri`: the `redirect_uri` of the discovery document, or `custos://oauth2callback` when the document has none ([Redirect URI](#redirect-uri))
   - `scope` from the discovery document, joined with spaces
   - `state`, `code_challenge`, and `code_challenge_method=S256`
3. The user logs in. The service redirects the browser to the `redirect_uri`. The browser then opens `custos://oauth2callback`, and the operating system gives this URI to Custos.
4. Custos makes sure that `state` is the same. It then sends the code, the code verifier, and the same `redirect_uri` as in step 2 to the `token_endpoint`.
5. Custos keeps the access token, the refresh token, and the expiry time in the credential store of the operating system.

## Requirements for a service

- The authorization endpoint MUST accept the redirect URI `custos://oauth2callback`. This is a private-use URI scheme ([RFC 8252 section 7.1](https://www.rfc-editor.org/rfc/rfc8252#section-7.1)). Custos registers the scheme with the operating system. An older Custos uses this URI also when the discovery document has a `redirect_uri`.
- When the discovery document has a `redirect_uri`, the authorization endpoint MUST also accept that URI.
- The authorization endpoint MUST require PKCE with S256.
- The token endpoint MUST accept a public client without client authentication.
- The token endpoint SHOULD issue a refresh token, so that the session lasts longer than one access token.
- The `client_id` MAY be an HTTPS URL to a Client ID Metadata Document. The authorization server then gets the client registration from that URL. Custos does not read the document.

A service can point these endpoints at an identity provider, or it can implement them on top of its own login, for example a form. Custos does not see the difference.

## Redirect URI

The redirect URI of Custos is the same for all services. A service can thus register it in advance.

- URI: `custos://oauth2callback`.
- The scheme `custos` is short, but it is not a reverse domain name as [RFC 8252 section 7.1](https://www.rfc-editor.org/rfc/rfc8252#section-7.1) recommends. A different application can register the same scheme. PKCE prevents the use of a stolen code by that application.
- The browser can ask the user before it opens Custos. This is normal.

When the browser opens `custos://oauth2callback` directly, it stays on the last page of the login, and the user does not see that the login is complete. A service can therefore name a page of its own in the member `redirect_uri` of the discovery document. That page:

- MUST send the browser on to `custos://oauth2callback`, with the query of the request unchanged, for example with a refresh or a link.
- SHOULD tell the user that Custos completes the login, and that the user can close the page.
- MUST NOT keep the code, and SHOULD prevent the cache and the `Referer` header of the page. PKCE prevents the use of the code without Custos.

The page cannot know whether the token request of Custos succeeds. Custos tells the user the result.

## Access tokens

- Custos sends the access token as `Authorization: Bearer {token}` ([RFC 6750](https://www.rfc-editor.org/rfc/rfc6750)).
- The token is opaque to Custos. Custos does not read its content.
- Before the access token expires, Custos SHOULD get a new one with the refresh token.

## Challenge

A protected endpoint answers `401` with a `WWW-Authenticate: Bearer` header when the token is missing, expired, or not valid.

When Custos gets `401`:

1. If Custos has a refresh token, it gets a new access token one time and sends the request again.
2. If that fails, or if Custos has no refresh token, Custos deletes its tokens. It tells the user that a login is necessary, and it starts the login when the user accepts.

Custos MUST NOT start a browser login without an action of the user, so that a broken service cannot open the browser again and again.

## Logout

Custos deletes its tokens. If the metadata document of the authorization server has a `revocation_endpoint`, Custos SHOULD revoke the refresh token first.
