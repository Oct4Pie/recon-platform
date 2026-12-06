import { DatePipe, DecimalPipe } from '@angular/common';
import { Component, inject, signal } from '@angular/core';
import { FormsModule } from '@angular/forms';
import { Api, AuditEntry, BreakItem, DailyReport, Operation, Run } from './api';

type Action = 'Assign' | 'Comment' | 'Escalate' | 'Resolve' | 'Propose' | 'Approve' | 'Reject';

@Component({
  selector: 'app-workbench',
  imports: [FormsModule, DatePipe, DecimalPipe],
  templateUrl: './workbench.html',
  styleUrl: './workbench.scss',
})
export class Workbench {
  protected readonly api = inject(Api);
  protected readonly task = new Operation();
  protected readonly runs = signal<Run[]>([]);
  protected readonly run = signal<Run | null>(null);
  protected readonly breaks = signal<BreakItem[]>([]);
  protected readonly chosen = signal<BreakItem | null>(null);
  protected readonly audit = signal<AuditEntry[]>([]);
  protected readonly report = signal<DailyReport | null>(null);
  protected readonly moreBreaks = signal(false);
  protected readonly moreRuns = signal(false);
  protected readonly moreAudit = signal(false);
  protected date = new Date().toISOString().slice(0, 10);
  protected status = '';
  protected rules = {
    useId: true,
    useAccount: true,
    useSecurity: true,
    quantity: '0',
    price: '0',
    settlementDays: 0,
  };
  protected showRules = false;
  protected action: Action | '' = '';
  protected note = '';
  protected assignee = '';

  constructor() {
    void this.refresh();
  }

  protected refresh(append = false) {
    return this.task.run(async () => {
      const before = append ? '?before=' + this.runs().at(-1)?.id : '';
      const runs = await this.api.get<Run[]>('/runs' + before);
      this.moreRuns.set(runs.length === 100);
      this.runs.set(append ? [...this.runs(), ...runs] : runs);
      const selected = runs.find((item) => item.id === this.run()?.id) ?? runs[0];
      if (selected && !append) await this.selectRun(selected);
    });
  }

  protected chooseRun(id: string) {
    const selected = this.runs().find((run) => run.id === Number(id));
    if (selected) return this.task.run(() => this.selectRun(selected));
    return Promise.resolve();
  }

  protected refreshBreaks(append = false) {
    return this.task.run(() => this.loadBreaks(append));
  }
  protected refreshAudit() {
    return this.task.run(() => this.loadAudit(true));
  }

  protected compare() {
    return this.task.run(async () => {
      const run = await this.api.post<Run>('/runs', { businessDate: this.date, rules: this.rules });
      this.runs.update((runs) => [run, ...runs]);
      await this.selectRun(run);
      this.task.notice.set(`Run #${run.id} complete.`);
    });
  }

  protected open(item: BreakItem) {
    return this.task.run(async () => {
      this.action = '';
      this.note = '';
      this.audit.set([]);
      const selected = await this.api.get<BreakItem>(`/breaks/${item.id}`);
      this.chosen.set(selected);
      this.assignee = selected.assignee ?? '';
      await this.loadAudit();
    });
  }

  protected apply() {
    return this.task.run(async () => {
      const item = this.chosen();
      if (!item || !this.action) return;
      const updated = await this.api.post<BreakItem>(`/breaks/${item.id}/actions`, {
        action: this.action,
        version: item.version,
        note: this.note,
        assignee: this.assignee,
      });
      this.chosen.set(updated);
      this.action = '';
      this.note = '';
      await Promise.all([this.loadAudit(), this.loadBreaks()]);
      this.task.notice.set(`Break #${item.id} updated.`);
    });
  }

  protected loadReport() {
    return this.task.run(async () => {
      const date = this.run()?.businessDate ?? this.date;
      this.report.set(await this.api.get<DailyReport>(`/reports/daily?date=${date}`));
    });
  }

  protected exportCsv() {
    return this.task.run(async () => {
      const run = this.run();
      if (run) await this.api.download(`/runs/${run.id}/export`, `run-${run.id}.csv`);
    });
  }

  protected noteFrom(entry: AuditEntry): string {
    return (JSON.parse(entry.details) as { Note?: string }).Note ?? '';
  }

  protected amount(value: string | null): string {
    return value?.replace(/(\.\d*?)0+$/, '$1').replace(/\.$/, '') ?? '—';
  }

  protected label(value: string): string {
    return value.replace(/([a-z])([A-Z])/g, '$1 $2');
  }

  private async selectRun(run: Run) {
    this.run.set(run);
    this.breaks.set([]);
    this.moreBreaks.set(false);
    this.chosen.set(null);
    this.report.set(null);
    this.action = '';
    this.status = '';
    await this.loadBreaks();
  }

  private async loadBreaks(append = false) {
    const run = this.run();
    if (!run) return;
    const query = new URLSearchParams();
    if (this.status) query.set('status', this.status);
    if (append) query.set('after', String(this.breaks().at(-1)?.id));
    const rows = await this.api.get<BreakItem[]>(`/runs/${run.id}/breaks?${query}`);
    this.moreBreaks.set(rows.length === 100);
    this.breaks.set(append ? [...this.breaks(), ...rows] : rows);
  }

  private async loadAudit(append = false) {
    const before = append ? '&before=' + this.audit().at(-1)?.id : '';
    const entries = await this.api.get<AuditEntry[]>(
      `/audit?entity=break&id=${this.chosen()?.id}${before}`,
    );
    this.moreAudit.set(entries.length === 100);
    this.audit.set(append ? [...this.audit(), ...entries] : entries);
  }
}
