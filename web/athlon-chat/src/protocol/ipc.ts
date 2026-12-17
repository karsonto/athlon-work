import type { BridgeMethod } from "./methods";

export type { BridgeMethod };

export interface RpcResponseMessage {
  command: "rpcResponse";
  id: string;
  ok: boolean;
  result?: unknown;
  error?: string;
}

export interface StatePatchMessage {
  command: "statePatch";
  topic: string;
  version: number;
  state: unknown;
}

export interface HostEventMessage {
  command: "hostEvent";
  event: string;
  payload?: unknown;
}

interface PendingRpc {
  resolve: (value: unknown) => void;
  reject: (reason: Error) => void;
  timer: ReturnType<typeof setTimeout>;
}

const DEFAULT_RPC_TIMEOUT_MS = 15000;

type HostEventListener = (payload: unknown) => void;

class WebBridgeIpcClient {
  private seq = 0;
  private pending = new Map<string, PendingRpc>();
  private eventListeners = new Map<string, Set<HostEventListener>>();

  invoke<T = unknown>(
    method: BridgeMethod | (string & {}),
    params?: Record<string, unknown>,
    timeoutMs = DEFAULT_RPC_TIMEOUT_MS
  ): Promise<T> {
    const id = `rpc-${++this.seq}`;
    return new Promise<T>((resolve, reject) => {
      const post = window.chrome?.webview?.postMessage;
      if (!post) {
        reject(new Error(`WebView bridge unavailable for '${method}'`));
        return;
      }

      const timer = setTimeout(() => {
        this.pending.delete(id);
        reject(new Error(`IPC timeout after ${timeoutMs}ms for '${method}'`));
      }, timeoutMs);

      this.pending.set(id, {
        resolve: (value) => resolve(value as T),
        reject,
        timer,
      });

      try {
        post.call(window.chrome?.webview, {
          type: "rpcRequest",
          id,
          method,
          params: params ?? null,
        });
      } catch (err) {
        clearTimeout(timer);
        this.pending.delete(id);
        reject(err instanceof Error ? err : new Error(String(err)));
      }
    });
  }

  /**
   * Sends dropped File objects to WebView2 via postMessageWithAdditionalObjects so the C# host
   * can resolve real filesystem paths through CoreWebView2File.Path.
   */
  invokeWithFiles<T = unknown>(
    method: string,
    files: File[],
    params?: Record<string, unknown>,
    timeoutMs = DEFAULT_RPC_TIMEOUT_MS
  ): Promise<T> {
    const webview = window.chrome?.webview as
      | (NonNullable<NonNullable<Window["chrome"]>["webview"]> & {
          postMessageWithAdditionalObjects?: (
            payload: Record<string, unknown>,
            additionalObjects: unknown[]
          ) => void;
        })
      | undefined;

    if (!webview?.postMessageWithAdditionalObjects) {
      return this.invoke<T>(method, params, timeoutMs);
    }

    const id = `rpc-${++this.seq}`;
    return new Promise<T>((resolve, reject) => {
      const timer = setTimeout(() => {
        this.pending.delete(id);
        reject(new Error(`IPC timeout after ${timeoutMs}ms for '${method}'`));
      }, timeoutMs);

      this.pending.set(id, {
        resolve: (value) => resolve(value as T),
        reject,
        timer,
      });

      try {
        webview.postMessageWithAdditionalObjects!(
          {
            type: "rpcRequest",
            id,
            method,
            params: params ?? null,
          },
          files
        );
      } catch (err) {
        clearTimeout(timer);
        this.pending.delete(id);
        reject(err instanceof Error ? err : new Error(String(err)));
      }
    });
  }

  handleRpcResponse(message: RpcResponseMessage): void {
    const entry = this.pending.get(message.id);
    if (!entry) return;
    clearTimeout(entry.timer);
    this.pending.delete(message.id);
    if (message.ok) {
      entry.resolve(message.result);
    } else {
      entry.reject(new Error(message.error || "IPC request failed"));
    }
  }

  subscribeEvent(eventName: string, listener: HostEventListener): () => void {
    let set = this.eventListeners.get(eventName);
    if (!set) {
      set = new Set();
      this.eventListeners.set(eventName, set);
    }
    set.add(listener);
    return () => {
      set?.delete(listener);
    };
  }

  handleHostEvent(message: HostEventMessage): void {
    const listeners = this.eventListeners.get(message.event);
    if (!listeners) return;
    listeners.forEach((listener) => listener(message.payload));
  }

  resetForTests(): void {
    this.pending.forEach((entry) => clearTimeout(entry.timer));
    this.pending.clear();
    this.eventListeners.clear();
  }
}

export const ipcClient = new WebBridgeIpcClient();
export { WebBridgeIpcClient };
