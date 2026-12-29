//! oops-tinyasr: speech recognition for oops as a separate process.
//!
//!     oops-tinyasr <model.tzf> <silero_vad.onnx> <tinylid.bin>
//!
//! Frames both ways: one byte of type, u32 LE length, payload.
//!
//! In:   'B' begin a recording; payload: languages to choose from ("en,ru"), empty = all the model has
//!       'A' audio: PCM16 LE, mono, 16 kHz
//!       'F' finish the recording; payload: the last of the audio
//!       'C' cancel it
//! Out:  'R' the models are loaded
//!       'T' the answer to every 'A': the whole text so far (not only the new part); may still change
//!       'D' the answer to 'F': the final text
//!       'E' instead of either: the reason
//!
//! 'B' and 'C' are not answered, so the caller always knows how many answers to wait for.
//!
//! End of stdin ends the program, so it cannot outlive oops.
//!
//! The engine recognizes in exactly one language, given before it starts. So the first seconds are held back until
//! the language is clear, and checked again as more is heard: two words are easily misjudged. A changed verdict
//! re-reads the recording from the start, which takes a fraction of a second.

use std::io::{self, Read, Write};
use std::panic::{AssertUnwindSafe, catch_unwind};
use std::time::Instant;
use tinyasr::{Event, Models, Options, Session, Transcription, Word, lid};

const RATE: usize = tinyasr::SAMPLE_RATE as usize;
/// The language is judged after this much audio, then again each time there is twice as much, up to the last mark.
const FIRST_CHECK: usize = RATE * 3 / 2;
const LAST_CHECK: usize = RATE * 12;
/// Ten minutes is the longest recording oops allows; twice that is a broken caller.
const MAX_FRAME: usize = 64 * 1024 * 1024;

fn main() {
    let args: Vec<String> = std::env::args().skip(1).collect();
    let out = &mut io::stdout().lock();
    let [asr, vad, lang] = args.as_slice() else {
        let _ = send(out, b'E', "usage: oops-tinyasr <model.tzf> <silero_vad.onnx> <tinylid.bin>");
        std::process::exit(2);
    };
    let (models, lid) = match load(asr, vad, lang) {
        Ok(m) => m,
        Err(e) => {
            let _ = send(out, b'E', &e);
            std::process::exit(1);
        }
    };
    if send(out, b'R', "").is_err() {
        return;
    }

    let input = &mut io::stdin().lock();
    let mut rec: Option<Recording> = None;
    while let Some((kind, data)) = receive(input) {
        let step = catch_unwind(AssertUnwindSafe(|| match kind {
            b'B' => {
                rec = Some(Recording::new(&models, &lid, &String::from_utf8_lossy(&data)));
                None
            }
            b'A' => Some((b'T', rec.as_mut().map(|r| r.push(&data)).unwrap_or_default())),
            b'F' => Some((b'D', rec.take().map(|r| r.finish(&data)).unwrap_or_default())),
            b'C' => {
                rec = None;
                None
            }
            _ => None,
        }));
        let sent = match step {
            Ok(Some((k, text))) => send(out, k, &text),
            Ok(None) => Ok(()),
            Err(_) => {
                rec = None;
                send(out, b'E', "the recognizer failed on this recording")
            }
        };
        if sent.is_err() {
            return; // oops is gone
        }
    }
}

fn load(asr: &str, vad: &str, lang: &str) -> Result<(Models, lid::Model), String> {
    let mut models = Models::load_file(asr, vad).map_err(|e| format!("{asr}: {e}"))?;
    let mut lid = lid::Model::from_file(lang).map_err(|e| format!("{lang}: {e}"))?;
    let vad = std::fs::read(vad).map_err(|e| format!("{vad}: {e}"))?;
    lid.set_vad(&vad)?;
    // More than four gives nothing (measured by the authors), and the user is working on this machine meanwhile.
    let cores = std::thread::available_parallelism().map_or(1, |n| n.get());
    let threads = (cores / 2).clamp(1, 4);
    models.set_threads(threads);
    lid.set_threads(threads);
    Ok((models, lid))
}

struct Recording<'m> {
    models: &'m Models,
    lid: &'m lid::Model,
    langs: Vec<String>,
    pcm: Vec<f32>,
    quiet: usize,      // samples of silence before the speech
    next_check: usize, // in samples
    live: Option<Live<'m>>,
}

struct Live<'m> {
    lang: String,
    session: Session<'m>,
    committed: String,
    open: String,
}

impl<'m> Recording<'m> {
    fn new(models: &'m Models, lid: &'m lid::Model, wanted: &str) -> Self {
        let all = models.langs();
        let mut langs: Vec<String> =
            wanted.split(',').map(str::trim).filter(|w| all.iter().any(|a| a.eq_ignore_ascii_case(w))).map(String::from).collect();
        langs.sort();
        langs.dedup();
        if langs.is_empty() {
            langs = all.iter().map(|s| s.to_string()).collect();
        }
        Recording { models, lid, langs, pcm: Vec::new(), quiet: 0, next_check: FIRST_CHECK, live: None }
    }

    fn hear(&mut self, data: &[u8]) {
        self.pcm.extend(data.chunks_exact(2).map(|b| i16::from_le_bytes([b[0], b[1]]) as f32 / 32768.0));
    }

    /// None: only silence so far.
    fn language(&self) -> Option<String> {
        let langs: Vec<&str> = self.langs.iter().map(String::as_str).collect();
        self.lid.detect(&self.pcm, &langs).map(|(l, _)| l)
    }

    /// The whole text so far.
    fn push(&mut self, data: &[u8]) -> String {
        let from = self.pcm.len();
        self.hear(data);

        let mut fed = false;
        if self.pcm.len() >= self.next_check {
            match self.language() {
                Some(lang) => {
                    let heard = self.pcm.len() - self.quiet;
                    self.next_check =
                        if heard >= LAST_CHECK { usize::MAX } else { self.quiet + (heard * 2).max(FIRST_CHECK) };
                    if self.live.as_ref().is_none_or(|l| l.lang != lang) {
                        self.live = Live::new(self.models, lang);
                        if let Some(l) = &mut self.live {
                            l.feed(&self.pcm);
                        }
                        fed = true;
                    }
                }
                None => {
                    self.quiet = self.pcm.len();
                    self.next_check = self.quiet + RATE / 2;
                }
            }
        }
        let Some(live) = self.live.as_mut() else { return String::new() };
        if !fed {
            live.feed(&self.pcm[from..]);
        }
        live.text()
    }

    /// The final text: the language is judged by the whole recording, then a full-context pass over it.
    fn finish(mut self, last: &[u8]) -> String {
        self.hear(last);
        let Some(lang) = self.language() else {
            return String::new();
        };
        let Ok(mut file) = Transcription::new(self.models, &lang, tinyasr::DEFAULT_BEAM) else {
            return self.live.map(|l| l.text()).unwrap_or_default();
        };
        file.push(&self.pcm);
        file.finish();
        let mut text = String::new();
        for words in file {
            append(&mut text, &words);
        }
        text
    }
}

impl<'m> Live<'m> {
    fn new(models: &'m Models, lang: String) -> Option<Self> {
        let start = Instant::now();
        let options = Options { clock: Some(Box::new(move || start.elapsed().as_secs_f64())), ..Default::default() };
        let session = Session::new(models, &lang, options).ok()?;
        Some(Live { lang, session, committed: String::new(), open: String::new() })
    }

    fn feed(&mut self, pcm: &[f32]) {
        for event in self.session.push(pcm) {
            match event {
                Event::Commit(words) => {
                    append(&mut self.committed, &words);
                    self.open.clear();
                }
                Event::Replace(words) => {
                    self.committed.clear();
                    append(&mut self.committed, &words);
                }
                Event::Partial { open, tail } => {
                    self.open.clear();
                    append(&mut self.open, &open);
                    append(&mut self.open, &tail);
                }
                Event::Eou { .. } => {}
            }
        }
    }

    fn text(&self) -> String {
        match (self.committed.is_empty(), self.open.is_empty()) {
            (false, false) => format!("{} {}", self.committed, self.open),
            (true, _) => self.open.clone(),
            _ => self.committed.clone(),
        }
    }
}

fn append(text: &mut String, words: &[Word]) {
    for w in words {
        if !text.is_empty() && !w.join {
            text.push(' ');
        }
        text.push_str(&w.text);
    }
}

fn receive(input: &mut impl Read) -> Option<(u8, Vec<u8>)> {
    let mut head = [0u8; 5];
    input.read_exact(&mut head).ok()?;
    let len = u32::from_le_bytes([head[1], head[2], head[3], head[4]]) as usize;
    if len > MAX_FRAME {
        return None;
    }
    let mut data = vec![0u8; len];
    input.read_exact(&mut data).ok()?;
    Some((head[0], data))
}

fn send(out: &mut impl Write, kind: u8, text: &str) -> io::Result<()> {
    out.write_all(&[kind])?;
    out.write_all(&(text.len() as u32).to_le_bytes())?;
    out.write_all(text.as_bytes())?;
    out.flush()
}
