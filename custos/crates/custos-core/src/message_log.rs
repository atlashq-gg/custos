//! The log of the messages of the stream: one JSON object for each message, one message on each line
//! (JSON Lines). The file is `messages.jsonl` in the local data folder of Custos. At
//! [`crate::rotating_file::MAX_BYTES`], it becomes `messages.1.jsonl`, and a new file starts.
//!
//! The log is local. Custos sends it to no service.

use std::path::{Path, PathBuf};
use std::time::SystemTime;

use serde::Serialize;

use crate::rotating_file::RotatingFile;
use crate::stream::Message;

/// The log file of the messages.
#[derive(Debug, Clone, PartialEq, Eq)]
pub struct MessageLog {
    file: RotatingFile,
}

/// One line of the log: the time when Custos got the message, and the members of the message.
#[derive(Serialize)]
struct Record<'a> {
    time: String,
    #[serde(flatten)]
    message: &'a Message,
}

impl MessageLog {
    /// The log in the file `path`, with the limit [`crate::rotating_file::MAX_BYTES`].
    #[must_use]
    pub fn new(path: PathBuf) -> Self {
        Self {
            file: RotatingFile::new(path),
        }
    }

    /// The log file of this user: `messages.jsonl` in the [`crate::config::data_dir`] of Custos.
    /// `None` when the folder is not known.
    #[must_use]
    pub fn desktop() -> Option<Self> {
        crate::config::data_dir().map(|dir| Self::new(dir.join("messages.jsonl")))
    }

    /// The path of the log file.
    #[must_use]
    pub fn path(&self) -> &Path {
        self.file.path()
    }

    /// Adds the message at the end of the log. An error goes to the log of the application only, so
    /// that a full disk does not stop the stream.
    pub fn append(&self, message: &Message, at: SystemTime) {
        if let Err(e) = self.try_append(message, at) {
            tracing::warn!("cannot write the message to {}: {e}", self.path().display());
        }
    }

    fn try_append(&self, message: &Message, at: SystemTime) -> std::io::Result<()> {
        let time = time::OffsetDateTime::from(at)
            .format(&time::format_description::well_known::Rfc3339)
            .map_err(std::io::Error::other)?;
        let mut line = serde_json::to_string(&Record { time, message })?;
        line.push('\n');
        self.file.append(line.as_bytes())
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
}
