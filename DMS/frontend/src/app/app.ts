import { Component, inject, signal } from '@angular/core';
import { RouterLink, RouterLinkActive, RouterOutlet } from '@angular/router';
import { AuthService } from './shared/services/auth.service';

/** Root component: renders the header/nav shell and the routed page content. */
@Component({
  selector: 'app-root',
  imports: [RouterOutlet, RouterLink, RouterLinkActive],
  templateUrl: './app.html',
})
export class App {
  protected readonly auth = inject(AuthService);
  protected readonly darkMode = signal(false);

  constructor() {
    try {
      this.darkMode.set(localStorage.getItem('theme') === 'dark');
    } catch {
      // Storage may be blocked by browser privacy settings.
    }
  }

  protected toggleTheme(): void {
    this.darkMode.update(enabled => !enabled);
    try {
      localStorage.setItem('theme', this.darkMode() ? 'dark' : 'light');
    } catch {
      // Keep the selected theme for this session.
    }
  }
}
