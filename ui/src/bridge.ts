// WebView2 ↔ 본체 메시지 통로. 브라우저에서 단독으로 열면(개발용) 아무 데도 보내지 않는다.

import type { HostMessage, UiMessage } from './types.ts';

interface WebViewBridge {
  postMessage(msg: unknown): void;
  addEventListener(type: 'message', fn: (e: { data: unknown }) => void): void;
}

const wv: WebViewBridge | undefined = (window as unknown as { chrome?: { webview?: WebViewBridge } }).chrome?.webview;

export const inHost = !!wv;

export function send(msg: UiMessage): void {
  if (wv) wv.postMessage(msg);
  else console.debug('[bridge] →', msg);
}

export function onHost(fn: (msg: HostMessage) => void): void {
  wv?.addEventListener('message', (e) => fn(e.data as HostMessage));
}
