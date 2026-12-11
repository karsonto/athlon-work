import { StrictMode } from "react";
import { createRoot } from "react-dom/client";
import "./styles/chat.css";
import { App } from "./App";
import { installHostBridge } from "./protocol/bridge";

installHostBridge();

const rootEl = document.getElementById("chat-root");
if (rootEl) {
  createRoot(rootEl).render(
    <StrictMode>
      <App />
    </StrictMode>
  );
}
