import { Injectable, signal } from '@angular/core';
import type { PublicClientApplication } from '@azure/msal-browser';

interface Config {
  demo: boolean;
  tenantId: string;
  clientId: string;
  scope: string;
}
interface Session {
  id: string;
  name: string;
  roles: string[];
}

export interface Run {
  id: number;
  businessDate: string;
  startedAt: string;
  scheduledSlot?: string;
  matched: number;
  breaks: number;
  internalRows: number;
  externalRows: number;
}

export interface BreakItem {
  id: number;
  kind: string;
  externalId: string;
  account: string;
  security: string;
  flags: string;
  status: string;
  internalCount: number;
  externalCount: number;
  internalQuantity: string | null;
  externalQuantity: string | null;
  internalPrice: string | null;
  externalPrice: string | null;
  internalSettlement: string | null;
  externalSettlement: string | null;
  assignee: string | null;
  proposal: string | null;
  proposedBy: string | null;
  version: string;
}

export interface AuditEntry {
  id: number;
  actor: string;
  action: string;
  at: string;
  details: string;
}
export interface DailyReport {
  run: Run;
  statuses: { status: string; count: number }[];
  differences: { flags: string; count: number }[];
}
export interface Receipt {
  id: number;
  blobName: string;
  side: string;
  format: string;
  mappingVersion: number;
  accepted: number;
  rejected: number;
  receivedAt: string;
}
export interface Alias {
  id: number;
  side: string;
  kind: string;
  code: string;
  canonical: string;
  from: string;
  until: string | null;
}
export interface QuarantineRow {
  id: number;
  line: number;
  raw: string;
  rawTruncated: boolean;
  reason: string;
}

@Injectable({ providedIn: 'root' })
export class Api {
  readonly session = signal<Session | null>(null);
  readonly demo = signal(false);
  readonly demoUser = signal('alex');
  private config?: Config;
  private msal?: PublicClientApplication;

  async initialize() {
    const response = await fetch('/api/config');
    if (!response.ok) throw new Error('The API configuration could not be loaded.');
    this.config = (await response.json()) as Config;
    this.demo.set(this.config.demo);
    if (this.config.demo) {
      await this.switchUser(sessionStorage.getItem('recon.demoUser') || 'alex');
      return;
    }
    const { PublicClientApplication } = await import('@azure/msal-browser');
    this.msal = new PublicClientApplication({
      auth: {
        clientId: this.config.clientId,
        authority: `https://login.microsoftonline.com/${this.config.tenantId}`,
        redirectUri: window.location.origin,
      },
    });
    await this.msal.initialize();
    const result = await this.msal.handleRedirectPromise();
    const account = result?.account ?? this.msal.getAllAccounts()[0];
    if (account) {
      this.msal.setActiveAccount(account);
      this.session.set(await this.get<Session>('/session'));
    }
  }

  async switchUser(user: string) {
    this.demoUser.set(user);
    this.session.set(await this.get<Session>('/session'));
    sessionStorage.setItem('recon.demoUser', user);
  }

  async signIn() {
    if (this.msal && this.config) await this.msal.loginRedirect({ scopes: [this.config.scope] });
  }

  async signOut() {
    await this.msal?.logoutRedirect({ postLogoutRedirectUri: window.location.origin });
  }

  canEdit() {
    return this.hasRole('Analyst') || this.hasRole('Admin');
  }
  canApprove() {
    return this.hasRole('Approver') || this.hasRole('Admin');
  }
  hasRole(role: string) {
    return this.session()?.roles.includes(role) ?? false;
  }

  async get<T>(path: string): Promise<T> {
    return (await this.request(path)).json() as Promise<T>;
  }

  async post<T>(path: string, data: unknown): Promise<T> {
    const response = await this.request(path, {
      method: 'POST',
      headers: { 'Content-Type': 'application/json' },
      body: JSON.stringify(data),
    });
    return response.json() as Promise<T>;
  }

  async upload(name: string, file: File) {
    return this.request(`/files?name=${encodeURIComponent(name)}`, { method: 'POST', body: file });
  }

  async download(path: string, name: string) {
    const url = URL.createObjectURL(await (await this.request(path)).blob());
    const link = document.createElement('a');
    link.href = url;
    link.download = name;
    link.click();
    setTimeout(() => URL.revokeObjectURL(url), 1000);
  }

  private async request(path: string, options: RequestInit = {}) {
    const headers = new Headers(options.headers);
    if (this.demo()) {
      headers.set('X-Demo-User', this.demoUser());
    } else if (this.msal && this.config && this.msal.getActiveAccount()) {
      const request = { scopes: [this.config.scope] };
      try {
        const result = await this.msal.acquireTokenSilent(request);
        headers.set('Authorization', `Bearer ${result.accessToken}`);
      } catch (error) {
        const { InteractionRequiredAuthError } = await import('@azure/msal-browser');
        if (error instanceof InteractionRequiredAuthError)
          await this.msal.acquireTokenRedirect(request);
        throw error;
      }
    }
    const response = await fetch('/api' + path, { ...options, headers });
    if (!response.ok) {
      const problem = await response.json().catch(() => ({}));
      throw new Error(
        problem.detail ??
          (response.status === 403
            ? 'This account lacks the required application role.'
            : `Request failed (${response.status}).`),
      );
    }
    return response;
  }
}

export function message(error: unknown): string {
  return error instanceof Error ? error.message : 'An unexpected error occurred.';
}

export class Operation {
  readonly busy = signal(false);
  readonly error = signal('');
  readonly notice = signal('');

  async run(work: () => Promise<void>) {
    this.busy.set(true);
    this.error.set('');
    this.notice.set('');
    try {
      await work();
    } catch (error) {
      this.error.set(message(error));
    } finally {
      this.busy.set(false);
    }
  }
}
