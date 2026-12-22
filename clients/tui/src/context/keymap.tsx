import { createContext, createSignal, useContext, type Accessor, type JSX } from "solid-js";

export type FocusPane =
  | "composer"
  | "filetree"
  | "timeline"
  | "sidebar"
  | "approval"
  | "diff"
  | "terminal"
  | "dialog";

export interface KeymapContextValue {
  focus: Accessor<FocusPane>;
  setFocus: (pane: FocusPane) => void;
  previousFocus: () => FocusPane;
  restoreFocus: () => void;
}

const KeymapContext = createContext<KeymapContextValue>();

export function KeymapProvider(props: { initial?: FocusPane; children: JSX.Element }) {
  const [focus, setFocusRaw] = createSignal<FocusPane>(props.initial ?? "composer");
  let prev: FocusPane = "composer";

  const setFocus = (next: FocusPane) => {
    const cur = focus();
    if (cur !== next) {
      if (cur !== "dialog") prev = cur;
      setFocusRaw(next);
    }
  };

  return (
    <KeymapContext.Provider
      value={{
        focus,
        setFocus,
        previousFocus: () => prev,
        restoreFocus: () => setFocusRaw(prev),
      }}
    >
      {props.children}
    </KeymapContext.Provider>
  );
}

export function useKeymap(): KeymapContextValue {
  const ctx = useContext(KeymapContext);
  if (!ctx) throw new Error("useKeymap must be used within KeymapProvider");
  return ctx;
}
