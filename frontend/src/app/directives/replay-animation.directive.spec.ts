import { ChangeDetectionStrategy, Component, signal } from '@angular/core';
import { TestBed } from '@angular/core/testing';

import { ReplayAnimationDirective } from './replay-animation.directive';

@Component({
  imports: [ReplayAnimationDirective],
  template: `<span class="pulse" [appReplayAnimation]="value()">{{ value() }}</span>`,
  styles: `
    .pulse { display: inline-block; animation: pulse 10s linear; }
    @keyframes pulse { from { opacity: 0; } to { opacity: 1; } }
  `,
  changeDetection: ChangeDetectionStrategy.OnPush
})
class HostComponent {
  readonly value = signal(1);
}

describe('ReplayAnimationDirective', () => {
  function setUp() {
    const fixture = TestBed.createComponent(HostComponent);
    fixture.detectChanges();
    const span = fixture.nativeElement.querySelector('span') as HTMLElement;
    return { fixture, span, animation: () => span.getAnimations()[0] as Animation };
  }

  it('restarts the CSS animation on the same element when the value changes', async () => {
    const { fixture, span, animation } = setUp();
    const first = animation();
    first.currentTime = 5000; // half-way through

    fixture.componentInstance.value.set(2);
    fixture.detectChanges();
    await fixture.whenStable();

    expect(fixture.nativeElement.querySelector('span')).toBe(span); // not re-created
    expect(span.textContent).toBe('2');
    expect(Number(animation().currentTime)).toBeLessThan(1000); // started again
  });

  it('leaves the animation alone when the value is unchanged', async () => {
    const { fixture, animation } = setUp();
    animation().currentTime = 5000;

    fixture.componentInstance.value.set(1);
    fixture.detectChanges();
    await fixture.whenStable();

    expect(Number(animation().currentTime)).toBeGreaterThanOrEqual(5000);
  });
});
