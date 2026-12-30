import { TestBed } from '@angular/core/testing';
import { provideRouter } from '@angular/router';
import { vi } from 'vitest';
import { App } from './app';

describe('App', () => {
  beforeEach(async () => {
    await TestBed.configureTestingModule({
      imports: [App],
      providers: [provideRouter([])],
    }).compileComponents();
  });

  it('should create the app', () => {
    const fixture = TestBed.createComponent(App);
    const app = fixture.componentInstance;
    expect(app).toBeTruthy();
  });

  it('should render title', async () => {
    const fixture = TestBed.createComponent(App);
    await fixture.whenStable();
    const compiled = fixture.nativeElement as HTMLElement;
    const titleText = compiled.querySelector('h1')?.textContent || compiled.textContent || '';
    expect(titleText).toContain('Document Management System');
  });

  describe('dark mode', () => {
    beforeEach(() => localStorage.removeItem('theme'));

    afterEach(() => {
      vi.restoreAllMocks();
      localStorage.removeItem('theme');
    });

    it('defaults to light mode and saves each change from the header toggle', () => {
      const fixture = TestBed.createComponent(App);
      fixture.detectChanges();
      const root = fixture.nativeElement.firstElementChild as HTMLElement;
      const toggle = root.querySelector<HTMLButtonElement>('button[aria-label="Dark mode"]')!;

      expect(root.classList.contains('dark')).toBe(false);
      expect(toggle.getAttribute('aria-pressed')).toBe('false');

      toggle.click();
      fixture.detectChanges();
      expect(root.classList.contains('dark')).toBe(true);
      expect(toggle.getAttribute('aria-pressed')).toBe('true');
      expect(localStorage.getItem('theme')).toBe('dark');

      toggle.click();
      fixture.detectChanges();
      expect(root.classList.contains('dark')).toBe(false);
      expect(toggle.getAttribute('aria-pressed')).toBe('false');
      expect(localStorage.getItem('theme')).toBe('light');
    });

    it('restores the saved dark theme when the app starts', () => {
      localStorage.setItem('theme', 'dark');
      const fixture = TestBed.createComponent(App);
      fixture.detectChanges();

      expect(fixture.nativeElement.firstElementChild.classList.contains('dark')).toBe(true);
      expect(fixture.nativeElement.querySelector('button[aria-label="Dark mode"]')
        .getAttribute('aria-pressed')).toBe('true');
    });

    it('still switches themes when browser storage is blocked', () => {
      const blocked = () => { throw new DOMException('Storage blocked', 'SecurityError'); };
      vi.spyOn(Storage.prototype, 'getItem').mockImplementation(blocked);
      vi.spyOn(Storage.prototype, 'setItem').mockImplementation(blocked);

      const fixture = TestBed.createComponent(App);
      fixture.detectChanges();
      fixture.nativeElement.querySelector('button[aria-label="Dark mode"]').click();
      fixture.detectChanges();

      expect(fixture.nativeElement.firstElementChild.classList.contains('dark')).toBe(true);
    });
  });
});
