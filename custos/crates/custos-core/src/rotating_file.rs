//! A log file with a size limit. When the file becomes larger than the limit, it becomes the older
//! file, for example `custos.1.log` for `custos.log`, in place of the older file before. Then a new file
//! starts. Thus the two files use at most two times the limit.

use std::io::Write;
use std::path::{Path, PathBuf};

/// The default limit of a file before a new file starts.
pub const MAX_BYTES: u64 = 5 * 1024 * 1024;

/// A log file with a size limit. Each write adds the bytes at the end of the file. A write that does
/// not fit starts a new file first, so the write stays in one file.
#[derive(Debug, Clone, PartialEq, Eq)]
pub struct RotatingFile {
    path: PathBuf,
    max_bytes: u64,
}

impl RotatingFile {
    /// The file `path`, with the limit [`MAX_BYTES`].
    #[must_use]
    pub fn new(path: PathBuf) -> Self {
        Self::with_limit(path, MAX_BYTES)
    }

    /// The file `path`, with the limit `max_bytes`.
    #[must_use]
    pub fn with_limit(path: PathBuf, max_bytes: u64) -> Self {
        Self { path, max_bytes }
    }

    /// The path of the file.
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

    /// Adds `bytes` at the end of the file. Makes the folder when it does not exist.
    pub fn append(&self, bytes: &[u8]) -> std::io::Result<()> {
        if let Some(parent) = self.path.parent() {
            std::fs::create_dir_all(parent)?;
        }
        let size = std::fs::metadata(&self.path).map_or(0, |m| m.len());
        if size > 0 && size + bytes.len() as u64 > self.max_bytes {
            std::fs::rename(&self.path, self.old_path())?;
        }
        std::fs::OpenOptions::new()
            .create(true)
            .append(true)
            .open(&self.path)?
            .write_all(bytes)
    }
}

/// Each write is one [`RotatingFile::append`]. A writer that several threads share, such as the log of
/// the application, needs a lock around the file, so that two threads do not start a new file at once.
impl Write for RotatingFile {
    fn write(&mut self, bytes: &[u8]) -> std::io::Result<usize> {
        self.append(bytes)?;
        Ok(bytes.len())
    }

    fn flush(&mut self) -> std::io::Result<()> {
        Ok(())
    }
}

#[cfg(test)]
mod tests {
    use super::*;

    fn lines(path: &Path) -> Vec<String> {
        std::fs::read_to_string(path)
            .unwrap()
            .lines()
            .map(str::to_owned)
            .collect()
    }

    #[test]
    fn old_path_has_the_number_before_the_extension() {
        let file = |name: &str| RotatingFile::new(PathBuf::from("/logs").join(name)).old_path();
        assert_eq!(file("messages.jsonl"), PathBuf::from("/logs/messages.1.jsonl"));
        assert_eq!(file("custos.log"), PathBuf::from("/logs/custos.1.log"));
        assert_eq!(file("custos"), PathBuf::from("/logs/custos.1"));
    }

    #[test]
    fn full_file_becomes_the_old_file_and_a_new_file_starts() {
        let dir = tempfile::tempdir().unwrap();
        let line = |i: usize| format!("{i} {}\n", "x".repeat(50));
        // The limit holds two lines and a part of a third line.
        let size = line(0).len() as u64;
        let mut file = RotatingFile::with_limit(dir.path().join("logs").join("custos.log"), 2 * size + size / 2);

        for i in 0..6 {
            file.write_all(line(i).as_bytes()).unwrap();
        }
        let (current, old) = (lines(file.path()), lines(&file.old_path()));
        assert_eq!(current.len(), 2);
        assert_eq!(old.len(), 2);
        assert!(current[1].starts_with("5 "));
        assert!(old[0].starts_with("2 "));
        assert!(std::fs::metadata(file.path()).unwrap().len() <= file.max_bytes);
    }
}
