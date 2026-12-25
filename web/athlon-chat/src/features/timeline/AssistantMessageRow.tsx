import { memo, useEffect, useRef, useState, useSyncExternalStore } from "react";
import { Check, Copy, Download, RotateCcw, Square, Volume2 } from "lucide-react";
import { type AssistantEntry, type TtsPlaybackState } from "../../protocol/types";
import { postToHost } from "../../protocol/bridge";
import { ipcClient } from "../../protocol/ipc";
import { composerStore } from "../composer/composerStore";
import { formatResponseDuration, t, toSpeakableText } from "../../utils/i18n";
import { MarkdownContent } from "./MarkdownContent";

export const AssistantMessageRow = memo(function AssistantMessageRow({
  entry,
  ttsEnabled,
  ttsState,
  isTtsActive,
  themeVersion,
}: {
  entry: AssistantEntry;
  ttsEnabled: boolean;
  ttsState: TtsPlaybackState;
  isTtsActive: boolean;
  themeVersion: number;
}) {
  const [copied, setCopied] = useState(false);
  const [downloadOpen, setDownloadOpen] = useState(false);
  const isBusy = useSyncExternalStore(
    composerStore.subscribe,
    () => composerStore.getSnapshot().isBusy,
    () => composerStore.getSnapshot().isBusy
  );
  const menuRef = useRef<HTMLDivElement>(null);

  useEffect(() => {
    if (!copied) return;
    const id = window.setTimeout(() => setCopied(false), 1600);
    return () => window.clearTimeout(id);
  }, [copied]);

  useEffect(() => {
    if (!downloadOpen) return;
    const handleClickOutside = (e: MouseEvent) => {
      if (menuRef.current && !menuRef.current.contains(e.target as Node)) {
        setDownloadOpen(false);
      }
    };
    document.addEventListener("mousedown", handleClickOutside);
    return () => document.removeEventListener("mousedown", handleClickOutside);
  }, [downloadOpen]);

  const handleCopy = () => {
    postToHost({ type: "copy", text: entry.markdown });
    if (navigator.clipboard?.writeText) {
      navigator.clipboard.writeText(entry.markdown).catch(() => {});
    }
    setCopied(true);
  };

  const handleToggleTts = () => {
    if (isTtsActive && ttsState === "playing") {
      postToHost({ type: "stopAudio", messageId: entry.messageId });
      return;
    }
    const text = toSpeakableText(entry.markdown);
    if (!text) return;
    postToHost({ type: "playAudio", messageId: entry.messageId, text });
  };

  const durationText = formatResponseDuration(entry.responseDurationMs);
  const playing = isTtsActive && ttsState === "playing";
  const ttsError = isTtsActive && ttsState === "error";

  return (
    <div
      className="message-row assistant assistant-row"
      data-message-id={entry.messageId}
    >
      <div className="message-stack">
        <div className="bubble">
          <MarkdownContent
            content={entry.markdown}
            streaming={entry.streaming}
            themeVersion={themeVersion}
            className="message-content"
          />
        </div>
        {!entry.streaming && entry.markdown ? (
          <div className={`message-footer${downloadOpen ? " is-open" : ""}`}>
            <div className="message-actions">
              <button
                type="button"
                className={`message-action-btn${copied ? " copied" : ""}`}
                title={copied ? t("copied", "Copied") : t("copy", "Copy")}
                onClick={handleCopy}
              >
                {copied ? <Check size={13} strokeWidth={1.75} /> : <Copy size={13} strokeWidth={1.75} />}
              </button>
              {ttsEnabled ? (
                <button
                  type="button"
                  className={`message-action-btn${playing ? " playing" : ""}${
                    ttsError ? " tts-error" : ""
                  }`}
                  title={
                    playing
                      ? t("stop", "Stop")
                      : ttsError
                      ? t("ttsFailed", "Playback failed")
                      : t("play", "Read aloud")
                  }
                  onClick={handleToggleTts}
                >
                  {playing ? (
                    <Square size={12} strokeWidth={1.75} />
                  ) : (
                    <Volume2 size={13} strokeWidth={1.75} />
                  )}
                </button>
              ) : null}
              <button
                type="button"
                className="message-action-btn"
                title={t("regenerate", "Regenerate")}
                disabled={isBusy}
                onClick={() =>
                  void ipcClient
                    .invoke("composer.regenerate", { messageId: entry.messageId }, 120_000)
                    .catch(() => {})
                }
              >
                <RotateCcw size={13} strokeWidth={1.75} />
              </button>
              <div className="message-download" ref={menuRef}>
                <button
                  type="button"
                  className="message-action-btn"
                  title={t("download", "Download")}
                  onClick={() => setDownloadOpen((prev) => !prev)}
                >
                  <Download size={13} strokeWidth={1.75} />
                </button>
                {downloadOpen ? (
                  <div className="message-download-menu">
                    <button
                      type="button"
                      className="message-download-item"
                      onClick={() => {
                        setDownloadOpen(false);
                        postToHost({
                          type: "downloadReport",
                          format: "markdown",
                          messageId: entry.messageId,
                          markdown: entry.markdown,
                        });
                      }}
                    >
                      {t("downloadMarkdown", "Markdown")}
                    </button>
                    <button
                      type="button"
                      className="message-download-item"
                      onClick={() => {
                        setDownloadOpen(false);
                        postToHost({
                          type: "downloadReport",
                          format: "docx",
                          messageId: entry.messageId,
                          markdown: entry.markdown,
                        });
                      }}
                    >
                      {t("downloadWord", "Word (.docx)")}
                    </button>
                  </div>
                ) : null}
              </div>
            </div>
            {durationText ? <div className="message-meta">{durationText}</div> : null}
          </div>
        ) : durationText ? (
          <div className="message-footer">
            <div className="message-actions" />
            <div className="message-meta">{durationText}</div>
          </div>
        ) : null}
      </div>
    </div>
  );
});
