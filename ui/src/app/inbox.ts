import { DatePipe } from '@angular/common';
import { Component, inject, signal } from '@angular/core';
import { FormsModule } from '@angular/forms';
import { Alias, Api, Operation, QuarantineRow, Receipt } from './api';

@Component({
  selector: 'app-inbox',
  imports: [FormsModule, DatePipe],
  templateUrl: './inbox.html',
  styles: [
    `
      section {
        margin: 0 0 16px;
      }
      .input-row {
        display: flex;
        gap: 12px;
        flex-wrap: wrap;
        align-items: end;
        padding: 16px 19px;
      }
      .pagination {
        margin: 14px 19px;
      }
      pre {
        white-space: pre-wrap;
        overflow-wrap: anywhere;
        margin: 0;
        max-width: 600px;
      }
    `,
  ],
})
export class Inbox {
  protected readonly api = inject(Api);
  protected readonly task = new Operation();
  protected readonly receipts = signal<Receipt[]>([]);
  protected readonly aliases = signal<Alias[]>([]);
  protected readonly rows = signal<QuarantineRow[]>([]);
  protected readonly selected = signal<Receipt | null>(null);
  protected readonly moreReceipts = signal(false);
  protected readonly moreAliases = signal(false);
  protected readonly moreRows = signal(false);
  protected file?: File;
  protected source = 'internal';
  protected alias = {
    side: 'Internal',
    kind: 'Account',
    code: '',
    canonical: '',
    from: '',
    until: '',
  };

  constructor() {
    void this.refresh();
  }

  protected refresh(append = false) {
    return this.task.run(async () => {
      const before = append ? '?before=' + this.receipts().at(-1)?.id : '';
      const rows = await this.api.get<Receipt[]>('/receipts' + before);
      this.moreReceipts.set(rows.length === 100);
      this.receipts.set(append ? [...this.receipts(), ...rows] : rows);
    });
  }

  protected choose(event: Event) {
    this.file = (event.target as HTMLInputElement).files?.[0];
  }

  protected upload() {
    return this.task.run(async () => {
      if (!this.file) return;
      const extension = this.file.name.slice(this.file.name.lastIndexOf('.')).toLowerCase();
      await this.api.upload(`${this.source}-upload${extension}`, this.file);
      this.task.notice.set(
        `Uploaded ${this.file.name}. Refresh receipts after the inbox worker processes it.`,
      );
    });
  }

  protected open(receipt: Receipt, append = false) {
    return this.task.run(async () => {
      const after = append ? '?after=' + this.rows().at(-1)?.id : '';
      const rows = await this.api.get<QuarantineRow[]>(
        `/receipts/${receipt.id}/quarantine${after}`,
      );
      this.selected.set(receipt);
      this.moreRows.set(rows.length === 100);
      this.rows.set(append ? [...this.rows(), ...rows] : rows);
    });
  }

  protected addAlias() {
    return this.task.run(async () => {
      await this.api.post('/aliases', { ...this.alias, until: this.alias.until || null });
      this.alias.code = '';
      this.task.notice.set('Reference alias added.');
      await this.loadAliases(false);
    });
  }

  protected refreshAliases(append = false) {
    return this.task.run(() => this.loadAliases(append));
  }

  private async loadAliases(append: boolean) {
    const after = append ? '?after=' + this.aliases().at(-1)?.id : '';
    const rows = await this.api.get<Alias[]>('/aliases' + after);
    this.moreAliases.set(rows.length === 100);
    this.aliases.set(append ? [...this.aliases(), ...rows] : rows);
  }
}
