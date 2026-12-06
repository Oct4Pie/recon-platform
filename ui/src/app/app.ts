import { Component, inject, signal } from '@angular/core';
import { Api, message } from './api';
import { Inbox } from './inbox';
import { Workbench } from './workbench';

@Component({
  selector: 'app-root',
  imports: [Inbox, Workbench],
  templateUrl: './app.html',
  styleUrl: './app.scss',
})
export class App {
  protected readonly api = inject(Api);
  protected readonly view = signal<'workbench' | 'inbox'>('workbench');
  protected readonly loading = signal(true);
  protected readonly error = signal('');

  constructor() {
    void this.api
      .initialize()
      .catch((error) => this.error.set(message(error)))
      .finally(() => this.loading.set(false));
  }

  protected async switchUser(event: Event) {
    this.error.set('');
    try {
      await this.api.switchUser((event.target as HTMLSelectElement).value);
    } catch (error) {
      this.error.set(message(error));
    }
  }

  protected async signIn() {
    try {
      await this.api.signIn();
    } catch (error) {
      this.error.set(message(error));
    }
  }
}
