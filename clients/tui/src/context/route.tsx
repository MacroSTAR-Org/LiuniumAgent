import { createContext, createSignal, useContext, type ParentProps } from "solid-js";

export type AppRoute = "home" | "session";

export interface RouteContextValue {
  route: () => AppRoute;
  goHome: () => void;
  openSession: (sessionId?: string) => void;
}

const RouteContext = createContext<RouteContextValue>();

export function RouteProvider(props: ParentProps<{ initialRoute?: AppRoute }>) {
  const [route, setRoute] = createSignal<AppRoute>(props.initialRoute ?? "home");
  return (
    <RouteContext.Provider
      value={{
        route,
        goHome: () => setRoute("home"),
        openSession: () => setRoute("session"),
      }}
    >
      {props.children}
    </RouteContext.Provider>
  );
}

export function useRoute(): RouteContextValue {
  const ctx = useContext(RouteContext);
  if (!ctx) {
    return { route: () => "home", goHome: () => {}, openSession: () => {} };
  }
  return ctx;
}
