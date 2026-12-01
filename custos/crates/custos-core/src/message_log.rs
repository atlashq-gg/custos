//! The log of the messages of the stream: one JSON object for each message, one message on each line
//! (JSON Lines). The file is `messages.jsonl` in the local data folder of Custos. When the file
//! becomes larger than [`MAX_BYTES`], it becomes `messages.1.jsonl`, in place of the older file, and a
//! new file starts. Thus the log uses at most two times [`MAX_BYTES`].
//!
//! The log is local. Custos sends it to no service.

use std::io::Write;
use std::path::{Path, PathBuf};
use std::time::SystemTime;

use serde::Serialize;

use crate::stream::Message;

/// The largest size of the log file before a new file starts.
pub const MAX_BYTES: u64 = 5 * 1024 * 1024;

/// The log file of the messages.
#[derive(Debug, Clone, PartialEq, Eq)]
pub struct MessageLog {
    path: PathBuf,
    max_bytes: u64,
}

/// One line of the log: the time when Custos got the message, and the members of the message.
#[derive(Serialize)]
struct Record<'a> {
    time: String,
    #[serde(flatten)]
    message: &'a Message,
}

impl MessageLog {
    /// The log in the file `path`, with the limit [`MAX_BYTES`].
    #[must_use]
    pub fn new(path: PathBuf) -> Self {
        Self {
            path,
            max_bytes: MAX_BYTES,
        }
    }

    /// The log file of this user: `messages.jsonl` in `$XDG_DATA_HOME/custos` on Linux, and in
    /// `%LOCALAPPDATA%\custos` on Windows. `None` when the folder is not known.
    #[must_use]
    pub fn desktop() -> Option<Self> {
        dirs::data_local_dir().map(|dir| Self::new(dir.join("custos").join("messages.jsonl")))
    }

    /// The path of the log file.
    #[must_use]
    pub fn path(&self) -> &Path {
        &self.path
    }

    /// The path of the older file: `messages.1.jsonl` for `messages.jsonl`.
    #[must_use]
    pub fn old_path(&self) -> PathBuf {
        let stem = self.path.file_stem().unwrap_or_default().to_string_lossy();
        let name = match self.path.extension() {
            Some(extension) => format!("{stem}.1.{}", extension.to_string_lossy()),
            None => format!("{stem}.1"),
        };
        self.path.with_file_name(name)
    }

    /// Adds the message at the end of the log. An error goes to the log of the application only, so
    /// that a full disk does not stop the stream.
    pub fn append(&self, message: &Message, at: SystemTime) {
        if let Err(e) = self.try_append(message, at) {
            tracing::warn!("cannot write the message to {}: {e}", self.path.display());
        }
    }

    fn try_append(&self, message: &Message, at: SystemTime) -> std::io::Result<()> {
        let time = time::OffsetDateTime::from(at)
            .format(&time::format_description::well_known::Rfc3339)
            .map_err(std::io::Error::other)?;
        let mut line = serde_json::to_string(&Record { time, message })?;
        line.push('\n');

        if let Some(parent) = self.path.parent() {
            std::fs::create_dir_all(parent)?;
        }
        let size = std::fs::metadata(&self.path).map_or(0, |m| m.len());
        if size > 0 && size + line.len() as u64 > self.max_bytes {
            std::fs::rename(&self.path, self.old_path())?;
        }
        std::fs::OpenOptions::new()
            .create(true)
            .append(true)
            .open(&self.path)?
            .write_all(line.as_bytes())
    }
}

#[cfg(test)]
mod tests {
    use std::time::Duration;

    use super::*;

    fn message(json: &str) -> Message {
        serde_json::from_str(json).unwrap()
    }

    fn lines(path: &Path) -> Vec<serde_json::Value> {
        std::fs::read_to_string(path)
            .unwrap()
            .lines()
            .map(|line| serde_json::from_str(line).unwrap())
            .collect()
    }

    #[test]
    fn each_message_is_one_json_line_with_its_time() {
        let dir = tempfile::tempdir().unwrap();
        let log = MessageLog::new(dir.path().join("custos").join("messages.jsonl"));
        // 2025-12-01 12:00 UTC.
        let at = SystemTime::UNIX_EPOCH + Duration::from_hours(490_164);

        log.append(
            &message(r#"{"kind":"event","reference":"s:1","text":"Depot\nRifle +2","source":"custos"}"#),
            at,
        );
        log.append(
            &message(r#"{"kind":"query","reference":"q1","state":"closed","text":"Yes.","cause":"answer"}"#),
            at,
        );

        assert_eq!(
            lines(log.path()),
            [
                serde_json::json!({
                    "time": "2025-12-01T12:00:00Z",
                    "kind": "event",
                    "reference": "s:1",
                    "text": "Depot\nRifle +2",
                    "source": "custos"
                }),
                serde_json::json!({
                    "time": "2025-12-01T12:00:00Z",
                    "kind": "query",
                    "reference": "q1",
                    "state": "closed",
                    "text": "Yes.",
                    "cause": "answer"
                }),
            ]
        );
    }

    #[test]
    fn full_file_becomes_the_old_file_and_a_new_file_starts() {
        let dir = tempfile::tempdir().unwrap();
        let text = |i: usize| message(&format!(r#"{{"kind":"event","text":"{i} {}"}}"#, "x".repeat(50)));
        let at = SystemTime::UNIX_EPOCH;
        // The limit holds two lines and a part of a third line.
        let probe = MessageLog::new(dir.path().join("probe.jsonl"));
        probe.append(&text(0), at);
        let line = std::fs::metadata(probe.path()).unwrap().len();
        let log = MessageLog {
            max_bytes: 2 * line + line / 2,
            ..MessageLog::new(dir.path().join("messages.jsonl"))
        };
        assert_eq!(log.old_path(), dir.path().join("messages.1.jsonl"));

        for i in 0..6 {
            log.append(&text(i), at);
        }
        let (current, old) = (lines(log.path()), lines(&log.old_path()));
        assert_eq!(current.len(), 2);
        assert_eq!(old.len(), 2);
        assert!(current[1]["text"].as_str().unwrap().starts_with("5 "));
        assert!(old[0]["text"].as_str().unwrap().starts_with("2 "));
        assert!(std::fs::metadata(log.path()).unwrap().len() <= log.max_bytes);
    }
}
