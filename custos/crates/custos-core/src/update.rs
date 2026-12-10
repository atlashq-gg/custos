//! The check for a newer stable release of Custos in the releases of its repository on GitHub. The
//! request sends no data of the user: only the version of Custos, in the `User-Agent` header.

use std::time::Duration;

use reqwest::header::ACCEPT;
use serde::Deserialize;
use url::Url;

use crate::lines::{ERROR_LIFETIME, Kind, Notification};

/// The version of this Custos.
pub const VERSION: &str = env!("CARGO_PKG_VERSION");
/// The start of the tag of a release of Custos. The repository also has the releases of other projects.
const TAG_PREFIX: &str = "custos-";

/// A newer stable release of Custos.
#[derive(Debug, Clone, PartialEq, Eq)]
pub struct Release {
    /// For example `0.6.0`.
    pub version: String,
    /// The page of the release.
    pub url: Url,
}

impl Release {
    /// The message that tells the user about the release. It stays as long as an error, so that the
    /// user does not miss it.
    #[must_use]
    pub fn notification(&self) -> Notification {
        Notification {
            reference: Some(Kind::Update.into()),
            title: "Custos".into(),
            body: format!(
                "Custos {} is available. This version is {VERSION}. Get it from the tray menu.",
                self.version
            ),
            is_error: false,
            lifetime: ERROR_LIFETIME,
        }
    }
}

/// The members of a release of the GitHub API that Custos uses.
#[derive(Debug, Deserialize)]
struct GitHubRelease {
    tag_name: String,
    html_url: Url,
    draft: bool,
    prerelease: bool,
}

/// A version as major, minor, patch, and true for a stable version. A pre-release, for example
/// `0.5.0-alpha.1`, comes before the stable version.
type Version = (u64, u64, u64, bool);

fn parse(text: &str) -> Option<Version> {
    let (core, stable) = text.split_once('-').map_or((text, true), |(core, _)| (core, false));
    let mut parts = core.split('.').map(|part| part.parse::<u64>().ok());
    let version = (parts.next()??, parts.next()??, parts.next()??, stable);
    parts.next().is_none().then_some(version)
}

/// The newest stable release in `releases` that is newer than `current`.
fn newer(current: &str, releases: Vec<GitHubRelease>) -> Option<Release> {
    let current = parse(current)?;
    releases
        .into_iter()
        .filter(|release| !release.draft && !release.prerelease)
        .filter_map(|release| {
            let version = release.tag_name.strip_prefix(TAG_PREFIX)?;
            let parsed = parse(version).filter(|parsed| parsed.3 && *parsed > current)?;
            Some((
                parsed,
                Release {
                    version: version.to_owned(),
                    url: release.html_url,
                },
            ))
        })
        .max_by_key(|(parsed, _)| *parsed)
        .map(|(_, release)| release)
}

/// The newest stable release that is newer than `current`, from the releases at `api`, the URL of a
/// repository in the GitHub API.
pub async fn newer_release(client: &reqwest::Client, api: &Url, current: &str) -> reqwest::Result<Option<Release>> {
    let url = format!("{}/releases?per_page=100", api.as_str().trim_end_matches('/'));
    let releases = client
        .get(url)
        .header(ACCEPT, "application/vnd.github+json")
        .send()
        .await?
        .error_for_status()?
        .json()
        .await?;
    Ok(newer(current, releases))
}

/// The newest stable release that is newer than this Custos, from the repository of Custos.
pub async fn check() -> Result<Option<Release>, String> {
    let api = repository_api(env!("CARGO_PKG_REPOSITORY")).ok_or("the repository is not on GitHub")?;
    let client = reqwest::Client::builder()
        .user_agent(concat!("Custos/", env!("CARGO_PKG_VERSION")))
        .timeout(Duration::from_secs(30))
        .build()
        .map_err(|e| e.to_string())?;
    newer_release(&client, &api, VERSION).await.map_err(|e| e.to_string())
}

/// The URL of a repository in the GitHub API, from its URL on GitHub.
fn repository_api(repository: &str) -> Option<Url> {
    let path = repository.strip_prefix("https://github.com/")?.trim_end_matches('/');
    Url::parse(&format!("https://api.github.com/repos/{path}")).ok()
}

#[cfg(test)]
mod tests {
    use super::*;
    use wiremock::matchers::{header, method, path, query_param};
    use wiremock::{Mock, MockServer, ResponseTemplate};

    fn release(tag: &str, prerelease: bool) -> serde_json::Value {
        serde_json::json!({
            "tag_name": tag,
            "html_url": format!("https://github.com/atlashq-gg/custos/releases/tag/{tag}"),
            "draft": false,
            "prerelease": prerelease,
        })
    }

    fn releases() -> serde_json::Value {
        serde_json::json!([
            release("server-0.9.0", false),
            release("custos-0.6.0-alpha.1", true),
            release("custos-0.5.1", false),
            release("custos-0.5.0", false),
            release("optio-1.0.0", false),
            release("custos/v0.2.0", false),
        ])
    }

    #[test]
    fn version_is_major_minor_patch_and_a_pre_release_comes_before() {
        assert_eq!(parse("0.5.0"), Some((0, 5, 0, true)));
        assert_eq!(parse("0.5.0-alpha.1"), Some((0, 5, 0, false)));
        assert!(parse("0.5.0") > parse("0.5.0-alpha.1"));
        assert!(parse("0.10.0") > parse("0.9.9"));
        for bad in ["0.5", "0.5.0.1", "v0.5.0", ""] {
            assert_eq!(parse(bad), None, "{bad}");
        }
    }

    #[test]
    fn newest_stable_release_of_custos_is_newer() {
        let releases = || serde_json::from_value(releases()).unwrap();
        let found = newer("0.5.0", releases()).unwrap();
        assert_eq!(found.version, "0.5.1");
        assert_eq!(
            found.url.as_str(),
            "https://github.com/atlashq-gg/custos/releases/tag/custos-0.5.1"
        );
        assert_eq!(newer("0.5.1", releases()), None);
        assert_eq!(newer("0.6.0-alpha.1", releases()), None);
        assert_eq!(newer("0.5.1-alpha.2", releases()).unwrap().version, "0.5.1");
    }

    #[test]
    fn repository_api_is_the_api_url_of_the_repository() {
        assert_eq!(
            repository_api(env!("CARGO_PKG_REPOSITORY")).unwrap().as_str(),
            "https://api.github.com/repos/atlashq-gg/custos"
        );
        assert_eq!(repository_api("https://example.com/custos"), None);
    }

    #[tokio::test]
    async fn releases_come_from_the_api() {
        let server = MockServer::start().await;
        Mock::given(method("GET"))
            .and(path("/repos/atlashq-gg/custos/releases"))
            .and(query_param("per_page", "100"))
            .and(header("accept", "application/vnd.github+json"))
            .respond_with(ResponseTemplate::new(200).set_body_json(releases()))
            .mount(&server)
            .await;
        let api = Url::parse(&format!("{}/repos/atlashq-gg/custos", server.uri())).unwrap();

        let found = newer_release(&reqwest::Client::new(), &api, "0.4.0").await.unwrap();
        assert_eq!(found.map(|r| r.version).as_deref(), Some("0.5.1"));
    }
}
