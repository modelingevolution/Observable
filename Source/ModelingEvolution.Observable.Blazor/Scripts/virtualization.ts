// Copied from https://github.com/dotnet/aspnetcore, tag v10.0.16, src/Components/Web.JS/src/Virtualize.ts
// (our own virtualized list, the owner 2026-12-21). The framework's copyright and MIT permission notice: THIRD-PARTY-NOTICES.txt.
// WE keep this copy in step with the framework (the tag above names the version it was copied from).
// Licensed to the .NET Foundation under one or more agreements.
// The .NET Foundation licenses this file to you under the MIT license.
//
// CHANGED from the copy: a JS module of this library (built to wwwroot/virtualization.js, imported by VirtualizedListJsInterop), not the
// framework's global; the dotNetHelper's observers are kept in a Map by the helper object (the framework reached into the helper's private
// dispatcher); scrollToOffset is new: it scrolls the list's scroll container to an item's exact offset (the sum of the heights before it,
// computed in .NET), so the item lands in view in one step. The spacers' intersection callbacks are as the framework's.

// The .NET helper object is opaque here: it has invokeMethodAsync and dispose.
interface DotNetObject {
  invokeMethodAsync(methodName: string, ...args: unknown[]): Promise<unknown>;
  dispose(): void;
}

interface Observers {
  intersectionObserver: IntersectionObserver;
  mutationObserverBefore: MutationObserver;
  mutationObserverAfter: MutationObserver;
}

const observersByHelper = new Map<DotNetObject, Observers>();

function findClosestScrollContainer(element: HTMLElement | null): HTMLElement | null {
  // If we recurse up as far as body or the document root, return null so that the
  // IntersectionObserver observes intersection with the top-level scroll viewport
  // instead of the with body/documentElement which can be arbitrarily tall.
  // See https://github.com/dotnet/aspnetcore/issues/37659 for more about what this fixes.
  if (!element || element === document.body || element === document.documentElement) {
    return null;
  }

  const style = getComputedStyle(element);

  if (style.overflowY !== 'visible') {
    return element;
  }

  return findClosestScrollContainer(element.parentElement);
}

export function init(dotNetHelper: DotNetObject, spacerBefore: HTMLElement, spacerAfter: HTMLElement, rootMargin = 50): void {
  // If the component was disposed before the JS interop call completed, the element references may be null
  // or the elements may have been disconnected from the DOM. Return early to avoid errors.
  if (!spacerBefore || !spacerAfter || !spacerBefore.isConnected || !spacerAfter.isConnected) {
    return;
  }

  // Overflow anchoring can cause an ongoing scroll loop, because when we resize the spacers, the browser
  // would update the scroll position to compensate. Then the spacer would remain visible and we'd keep on
  // trying to resize it.
  const scrollContainer = findClosestScrollContainer(spacerBefore);
  (scrollContainer || document.documentElement).style.overflowAnchor = 'none';

  const rangeBetweenSpacers = document.createRange();

  if (isValidTableElement(spacerAfter.parentElement)) {
    spacerBefore.style.display = 'table-row';
    spacerAfter.style.display = 'table-row';
  }

  const intersectionObserver = new IntersectionObserver(intersectionCallback, {
    root: scrollContainer,
    rootMargin: `${rootMargin}px`,
  });

  intersectionObserver.observe(spacerBefore);
  intersectionObserver.observe(spacerAfter);

  const mutationObserverBefore = createSpacerMutationObserver(spacerBefore);
  const mutationObserverAfter = createSpacerMutationObserver(spacerAfter);

  observersByHelper.set(dotNetHelper, { intersectionObserver, mutationObserverBefore, mutationObserverAfter });

  function createSpacerMutationObserver(spacer: HTMLElement): MutationObserver {
    // Without the use of thresholds, IntersectionObserver only detects binary changes in visibility,
    // so if a spacer gets resized but remains visible, no additional callbacks will occur. By unobserving
    // and reobserving spacers when they get resized, the intersection callback will re-run if they remain visible.
    const observerOptions = { attributes: true };
    const mutationObserver = new MutationObserver((_mutations: MutationRecord[], observer: MutationObserver): void => {
      // Check if the spacer is still in the DOM
      if (!spacer.isConnected) {
        return;
      }

      if (isValidTableElement(spacer.parentElement)) {
        observer.disconnect();
        spacer.style.display = 'table-row';
        observer.observe(spacer, observerOptions);
      }

      intersectionObserver.unobserve(spacer);
      intersectionObserver.observe(spacer);
    });

    mutationObserver.observe(spacer, observerOptions);

    return mutationObserver;
  }

  function intersectionCallback(entries: IntersectionObserverEntry[]): void {
    for (let i = 0; i < entries.length; i++) {
      const entry = entries[i];
      if (!entry.isIntersecting) {
        continue;
      }

      // Check if the spacers are still in the DOM. They may have been removed if the component was disposed.
      if (!spacerBefore.isConnected || !spacerAfter.isConnected) {
        return;
      }

      // The separation between the spacers is passed as the framework passes it; our list does not use it (it knows every item's height).
      rangeBetweenSpacers.setStartAfter(spacerBefore);
      rangeBetweenSpacers.setEndBefore(spacerAfter);
      const spacerSeparation = rangeBetweenSpacers.getBoundingClientRect().height;
      const containerSize = entry.rootBounds?.height;

      if (entry.target === spacerBefore) {
        dotNetHelper.invokeMethodAsync('OnSpacerBeforeVisible', entry.intersectionRect.top - entry.boundingClientRect.top, spacerSeparation, containerSize);
      } else if (entry.target === spacerAfter && spacerAfter.offsetHeight > 0) {
        // When we first start up, both the "before" and "after" spacers will be visible, but it's only relevant to raise a
        // single event to load the initial data. To avoid raising two events, skip the one for the "after" spacer if we know
        // it's meaningless to talk about any overlap into it.
        dotNetHelper.invokeMethodAsync('OnSpacerAfterVisible', entry.boundingClientRect.bottom - entry.intersectionRect.bottom, spacerSeparation, containerSize);
      }
    }
  }

  function isValidTableElement(element: HTMLElement | null): boolean {
    if (element === null) {
      return false;
    }

    return ((element instanceof HTMLTableElement && element.style.display === '') || element.style.display === 'table')
      || ((element instanceof HTMLTableSectionElement && element.style.display === '') || element.style.display === 'table-row-group');
  }
}

// NEW: scroll the list's scroll container so the item at `offset` px from the list's top (its height `height`) is in view. The list's top is the
// before-spacer's top (the spacer is the list's first element). 'nearest': an item fully in view does not move; one above or below is brought
// just inside the nearest edge. 'center': the item is centred. At once (no smooth scroll), so the next spacer callback sees the final position.
export function scrollToOffset(spacerBefore: HTMLElement, offset: number, height: number, align: string): void {
  if (!spacerBefore || !spacerBefore.isConnected) {
    return;
  }

  const container = findClosestScrollContainer(spacerBefore);
  const scroller = container ?? (document.scrollingElement as HTMLElement | null) ?? document.documentElement;
  const viewTop = container ? container.getBoundingClientRect().top : 0;
  const view = container ? container.clientHeight : window.innerHeight;
  const listTop = spacerBefore.getBoundingClientRect().top - viewTop + scroller.scrollTop;
  const top = listTop + offset;
  const bottom = top + height;
  const at = scroller.scrollTop;

  let target: number;
  if (align === 'center') {
    target = top - (view - height) / 2;
  } else if (top < at) {
    target = top;
  } else if (bottom > at + view) {
    target = bottom - view;
  } else {
    return;
  }

  scroller.scrollTop = Math.max(0, target);
}

export function dispose(dotNetHelper: DotNetObject): void {
  const observers = observersByHelper.get(dotNetHelper);

  if (observers) {
    observers.intersectionObserver.disconnect();
    observers.mutationObserverBefore.disconnect();
    observers.mutationObserverAfter.disconnect();

    observersByHelper.delete(dotNetHelper);
  }

  // Always dispose the dotNetHelper to release the DotNetObjectReference,
  // even if init() returned early and no observers were created.
  dotNetHelper.dispose();
}
