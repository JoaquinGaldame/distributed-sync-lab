import { createContext, useContext, type AnchorHTMLAttributes, type MouseEvent } from 'react';

export type Params = Record<string, string | null | undefined>;
export type Navigation = {
  path: string;
  params: URLSearchParams;
  href: (path: string, params?: Params) => string;
  go: (href: string) => void;
};

export const NavigationContext = createContext<Navigation>(null!);
export const useNavigation = () => useContext(NavigationContext);

export function target(path: string, params: Params = {}) {
  const query = new URLSearchParams();
  for (const [key, value] of Object.entries(params)) {
    if (value) query.set(key, value);
  }
  return query.size ? `${path}?${query}` : path;
}

export function Link({ href = '/', onClick, ...props }: AnchorHTMLAttributes<HTMLAnchorElement>) {
  const { go } = useNavigation();
  function navigate(event: MouseEvent<HTMLAnchorElement>) {
    onClick?.(event);
    if (event.defaultPrevented || event.button !== 0 || event.metaKey || event.ctrlKey ||
        event.shiftKey || event.altKey || props.target || !href.startsWith('/')) return;
    event.preventDefault();
    go(href);
  }
  return <a {...props} href={href} onClick={navigate} />;
}
