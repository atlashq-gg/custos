//! The time zone and the locale of the user, from the operating system. Custos sends them with a
//! question (spec/06-query.md), because the service cannot know them. A value that Custos cannot
//! detect, or that is not valid, is `None`: the service then uses UTC.

/// The most characters of a time zone (spec/06-query.md).
const MAX_TIME_ZONE: usize = 64;
/// The most characters of a locale (spec/06-query.md).
const MAX_LOCALE: usize = 35;

/// The IANA time zone of the operating system, for example `Europe/Oslo`.
#[must_use]
pub fn time_zone() -> Option<String> {
    iana_time_zone::get_timezone()
        .inspect_err(|e| tracing::debug!("cannot detect the time zone: {e}"))
        .ok()
        .and_then(|zone| valid_time_zone(&zone))
}

/// The locale of the operating system as a BCP 47 tag, for example `nb-NO`.
#[must_use]
pub fn locale() -> Option<String> {
    sys_locale::get_locale().and_then(|locale| language_tag(&locale))
}

/// The zone when it obeys the pattern of `time_zone` in spec/schemas/query.schema.json: parts of
/// letters, digits, `_`, `+`, and `-` between slashes, which start with a letter.
fn valid_time_zone(zone: &str) -> Option<String> {
    let part = |part: &str| !part.is_empty() && part.chars().all(|c| c.is_ascii_alphanumeric() || "_+-".contains(c));
    let valid =
        zone.len() <= MAX_TIME_ZONE && zone.starts_with(|c: char| c.is_ascii_alphabetic()) && zone.split('/').all(part);
    valid.then(|| zone.to_owned())
}

/// The BCP 47 tag of a locale, when it obeys the pattern of `locale` in
/// spec/schemas/query.schema.json. A POSIX locale such as `nb_NO.UTF-8@euro` becomes `nb-NO`. The
/// locales `C` and `POSIX` have no language, so they give `None`.
fn language_tag(locale: &str) -> Option<String> {
    let tag = locale.split(['.', '@']).next()?.replace('_', "-");
    let mut parts = tag.split('-');
    let language = parts
        .next()
        .is_some_and(|l| (2..=8).contains(&l.len()) && l.chars().all(|c| c.is_ascii_alphabetic()));
    let valid = language
        && !tag.eq_ignore_ascii_case("POSIX")
        && tag.len() <= MAX_LOCALE
        && parts.all(|part| (1..=8).contains(&part.len()) && part.chars().all(|c| c.is_ascii_alphanumeric()));
    valid.then_some(tag)
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn posix_locale_becomes_a_language_tag() {
        assert_eq!(language_tag("nb_NO.UTF-8").as_deref(), Some("nb-NO"));
        assert_eq!(language_tag("de_DE@euro").as_deref(), Some("de-DE"));
        assert_eq!(language_tag("en-US").as_deref(), Some("en-US"));
        assert_eq!(language_tag("zh-Hant-TW").as_deref(), Some("zh-Hant-TW"));
    }

    #[test]
    fn locale_with_no_language_or_not_valid_is_none() {
        for bad in [
            "C",
            "POSIX",
            "c.UTF-8",
            "",
            "en_",
            "en US",
            "1x-NO",
            &"en-abc".repeat(6),
        ] {
            assert_eq!(language_tag(bad), None, "{bad}");
        }
    }

    #[test]
    fn time_zone_is_an_iana_name_with_a_limit() {
        assert_eq!(valid_time_zone("Europe/Oslo").as_deref(), Some("Europe/Oslo"));
        assert_eq!(valid_time_zone("Etc/GMT+1").as_deref(), Some("Etc/GMT+1"));
        assert_eq!(
            valid_time_zone("America/Argentina/Buenos_Aires").as_deref(),
            Some("America/Argentina/Buenos_Aires")
        );
        for bad in [
            "",
            "Europe/Oslo ",
            "zone;",
            "Europe//Oslo",
            "/UTC",
            "1Zone",
            &"A".repeat(65),
        ] {
            assert_eq!(valid_time_zone(bad), None, "{bad}");
        }
    }
}
