import hljs from "highlight.js/lib/core";
import powershell from "highlight.js/lib/languages/powershell";
import dos from "highlight.js/lib/languages/dos";
import vbscript from "highlight.js/lib/languages/vbscript";
import javascript from "highlight.js/lib/languages/javascript";
import xml from "highlight.js/lib/languages/xml";
import "./script-viewer.css";

const HighlightLimit = 1024 * 1024;
const code = document.querySelector<HTMLElement>("#script-content");
type ScriptViewerWindow = Window & {
    setScriptContent: (text: string, language: string) => void;
    chrome?: {
        webview?: {
            addEventListener: (name: string, handler: (event: MessageEvent) => void) => void;
            postMessage: (message: unknown) => void;
        };
    };
};
const scriptWindow = window as unknown as ScriptViewerWindow;

hljs.registerLanguage("powershell", powershell);
hljs.registerLanguage("dos", dos);
hljs.registerLanguage("vbscript", vbscript);
hljs.registerLanguage("javascript", javascript);
hljs.registerLanguage("xml", xml);

function languageId(language: string): string | null {
    switch ((language || "").toLowerCase()) {
        case "powershell": return "powershell";
        case "batch": return "dos";
        case "vbscript": return "vbscript";
        case "jscript": return "javascript";
        case "windowsscriptfile": return "xml";
        default: return null;
    }
}

Object.assign(scriptWindow, {
    setScriptContent(text: string, language: string) {
        if (!code) return;
        code.textContent = text;
        delete code.dataset.highlighted;
        const id = languageId(language);
        if (id && text.length <= HighlightLimit) {
            try {
                code.className = `language-${id}`;
                hljs.highlightElement(code);
            } catch {
                code.textContent = text;
            }
        } else {
            code.className = "";
        }
    },
});

const bridge = scriptWindow.chrome?.webview;
bridge?.addEventListener("message", event => {
    if (event.data?.type === "script") {
        const payload = event.data as { text: string; language: string; theme?: string; wrap?: boolean };
        document.documentElement.dataset.wrap = payload.wrap === false ? "off" : "on";
        if (payload.theme === "light" || payload.theme === "dark") {
            document.documentElement.dataset.theme = payload.theme;
        }
        scriptWindow.setScriptContent(payload.text, payload.language);
    }
});
bridge?.postMessage({ type: "ready" });
