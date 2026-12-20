import { Directive, ElementRef, afterRenderEffect, inject, input } from '@angular/core';

/**
 * Replays the element's CSS animations whenever the bound value changes, e.g. the cart badge's "pop" on every new
 * count: `<span [appReplayAnimation]="cart.count()">`. The element is kept; only its animations restart.
 *
 * (The alternative, `@for (x of [value]; track x)`, re-creates the element instead, which Angular reports as a
 * performance problem in development: NG0956.)
 *
 * The animation itself stays in CSS, so `prefers-reduced-motion` rules still apply. On the first render the CSS
 * animation plays by itself; nothing is replayed. It does nothing during server-side rendering.
 */
@Directive({ selector: '[appReplayAnimation]' })
export class ReplayAnimationDirective {
  /** The value to watch; any change (compared with `Object.is`) replays the animations. */
  readonly appReplayAnimation = input.required<unknown>();

  private readonly element = inject<ElementRef<HTMLElement>>(ElementRef);

  constructor() {
    let rendered = false;
    let previous: unknown;

    // Runs only in the browser, after Angular has updated the DOM.
    afterRenderEffect(() => {
      const value = this.appReplayAnimation();
      if (rendered && !Object.is(value, previous)) {
        for (const animation of this.element.nativeElement.getAnimations?.() ?? []) {
          animation.cancel();
          animation.play();
        }
      }
      rendered = true;
      previous = value;
    });
  }
}
