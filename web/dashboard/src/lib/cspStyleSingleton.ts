import { useEffect } from 'react';

/**
 * Stand-in for `react-style-singleton`, wired in through a Vite alias.
 *
 * Radix dialogs lock page scrolling through react-remove-scroll, which writes a <style> element at
 * runtime. The server's Content Security Policy (style-src 'self') blocks that, so the lock failed
 * and the browser logged a violation. Here the lock is a class on <html>, styled in app.css
 * (`html.scroll-locked`), so nothing is injected and the policy stays strict. Wheel and touch
 * blocking outside the dialog is done by react-remove-scroll in JavaScript and is unaffected.
 */
let locks = 0;

function lock() {
  locks += 1;
  document.documentElement.classList.add('scroll-locked');
  return () => {
    locks = Math.max(0, locks - 1);
    if (locks === 0) document.documentElement.classList.remove('scroll-locked');
  };
}

export function styleSingleton() {
  return function Sheet(): null {
    useEffect(lock, []);
    return null;
  };
}

export function styleHookSingleton() {
  return (): void => {
    useEffect(lock, []);
  };
}

export function stylesheetSingleton() {
  let release: (() => void) | undefined;
  return {
    add: () => { release ??= lock(); },
    remove: () => { release?.(); release = undefined; },
  };
}
