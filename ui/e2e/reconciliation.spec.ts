import { createHash } from 'node:crypto';
import { expect, test } from '@playwright/test';

test('a Blob-triggered file creates an audited break which another operator can approve', async ({
  page,
  request,
}) => {
  const analyst = { 'X-Demo-User': 'alex' };
  const admin = { 'X-Demo-User': 'casey' };
  const suffix = String(Date.now());
  const date = new Date(Date.UTC(2090, 0, 1) + (Date.now() % 10_000) * 86_400_000)
    .toISOString()
    .slice(0, 10);
  const id = 'PLAY-' + suffix;
  for (const side of ['Internal', 'External']) {
    for (const [kind, code] of [
      ['Account', 'AC'],
      ['Security', 'SEC'],
    ]) {
      const response = await request.post('/api/aliases', {
        headers: admin,
        data: { side, kind, code: code + suffix, canonical: code, from: '2020-01-01' },
      });
      expect(response.ok(), await response.text()).toBeTruthy();
    }
  }

  const header = 'kind,id,account,security,date,quantity,price,settlement\n';
  const internal = Buffer.from(
    header +
      `trade,${id},AC${suffix},SEC${suffix},${date},50,9999999999999.999999,${date}\nbad,row`,
  );
  const external = Buffer.from(
    JSON.stringify([
      {
        kind: 'trade',
        id,
        account: 'AC' + suffix,
        security: 'SEC' + suffix,
        date,
        quantity: 40,
        price: 12,
        settlement: date,
      },
    ]),
  );
  await page.goto('/');
  await page.getByRole('button', { name: 'File inbox' }).click();
  await page
    .getByLabel('Source file')
    .setInputFiles({ name: 'book.csv', mimeType: 'text/csv', buffer: internal });
  await page.getByRole('button', { name: 'Upload file' }).click();
  await expect(page.getByRole('status')).toContainText('Uploaded book.csv');
  const replay = await request.post('/api/files?name=internal-replay.csv', {
    headers: analyst,
    data: internal,
  });
  expect(replay.status()).toBe(202);
  const custody = await request.post('/api/files?name=external-custody.json', {
    headers: analyst,
    data: external,
  });
  expect(custody.status()).toBe(202);

  const hash = createHash('sha256').update(internal).digest('hex').toUpperCase();
  const externalHash = createHash('sha256').update(external).digest('hex').toUpperCase();
  type Receipt = { id: number; hash: string; accepted: number; rejected: number };
  let receipts: Receipt[] = [];
  await expect
    .poll(
      async () => {
        receipts = (await (
          await request.get('/api/receipts', { headers: analyst })
        ).json()) as Receipt[];
        return receipts.filter((r) => [hash, externalHash].includes(r.hash)).length;
      },
      { timeout: 120_000 },
    )
    .toBe(2);
  const receipt = receipts.find((r) => r.hash === hash)!;
  expect(receipt).toMatchObject({ accepted: 1, rejected: 1 });
  await page.getByRole('button', { name: 'Refresh receipts' }).click();
  await page.getByRole('button', { name: '#' + receipt.id, exact: true }).click();
  await expect(page.getByText('CSV records must contain eight fields.')).toBeVisible();

  await page.getByRole('button', { name: 'Reconciliation', exact: true }).click();
  await page.getByLabel('Business date').fill(date);
  await page.getByRole('button', { name: 'Run comparison' }).click();
  await page.getByRole('button', { name: id, exact: true }).click();
  const details = page.getByRole('region', { name: 'Break details' });
  const action = details.getByLabel('Workflow action');
  const note = details.getByLabel('Note');
  const apply = details.getByRole('button', { name: 'Apply action' });
  await expect(details.getByText('50', { exact: true })).toBeVisible();
  await expect(details.getByText('9999999999999.999999', { exact: true })).toBeVisible();
  await action.selectOption('Assign');
  await details.getByLabel('Assignee').fill('Alex');
  await apply.click();
  await expect(details.getByText('Assigned', { exact: true })).toBeVisible();
  await action.selectOption('Comment');
  await note.fill('Confirmed custodian statement.');
  await apply.click();
  await expect(details.getByText('Confirmed custodian statement.')).toBeVisible();
  await action.selectOption('Escalate');
  await note.fill('Adjustments team review.');
  await apply.click();
  await expect(details.getByText('Escalated', { exact: true })).toBeVisible();
  await action.selectOption('Propose');
  await note.fill('Correct position by ten units.');
  await apply.click();
  await expect(details.getByText('Pending Approval', { exact: true })).toBeVisible();
  await action.selectOption('Approve');
  await note.fill('Self approval should fail.');
  await apply.click();
  await expect(page.getByRole('alert')).toContainText(
    'Another operator must review your adjustment.',
  );

  await page.getByLabel('Demo user').selectOption('blair');
  await expect(page.getByRole('button', { name: 'Run comparison' })).toHaveCount(0);
  await note.fill('Approved against the statement.');
  await apply.click();
  await expect(details.getByText('Resolved', { exact: true })).toBeVisible();
  await expect(details.getByText('Approved against the statement.')).toBeVisible();
  await page.getByRole('button', { name: 'Daily summary' }).click();
  await expect(page.getByText(`Daily summary for ${date}`)).toBeVisible();
  const download = page.waitForEvent('download');
  await page.getByRole('button', { name: 'Export CSV' }).click();
  expect((await download).suggestedFilename()).toMatch(/^run-\d+\.csv$/);

  const emptyRun = await request.post('/api/runs', {
    headers: analyst,
    data: { businessDate: '2100-01-01' },
  });
  expect(emptyRun.ok()).toBeTruthy();
  const { id: emptyRunId } = (await emptyRun.json()) as { id: number };
  await page.getByRole('button', { name: 'Refresh runs' }).click();
  const history = page.getByLabel('Run history');
  await expect(history.locator('option').filter({ hasText: '2100-01-01' })).toHaveCount(1);
  await page.route(`**/api/runs/${emptyRunId}/breaks?*`, (route) =>
    route.fulfill({ status: 503, json: { detail: 'Break list unavailable.' } }),
  );
  await history.selectOption(String(emptyRunId));
  await expect(page.getByRole('alert')).toContainText('Break list unavailable.');
  await expect(page.getByText(`Business date 2100-01-01 · Run #${emptyRunId}`)).toBeVisible();
  await expect(page.getByRole('button', { name: id, exact: true })).toHaveCount(0);
});

test('a stale browser edit can be retried after reopening the break', async ({ page, request }) => {
  const analyst = { 'X-Demo-User': 'alex' };
  const admin = { 'X-Demo-User': 'casey' };
  const date = '2077-02-03';
  const id = 'STALE-' + Date.now();
  for (const [kind, code] of [
    ['Account', id],
    ['Security', id],
  ]) {
    const response = await request.post('/api/aliases', {
      headers: admin,
      data: { side: 'Internal', kind, code, canonical: code, from: date },
    });
    expect(response.ok(), await response.text()).toBeTruthy();
  }
  const input = Buffer.from(
    JSON.stringify([
      {
        kind: 'trade',
        id,
        account: id,
        security: id,
        date,
        quantity: 50,
        price: 12,
        settlement: date,
      },
    ]),
  );
  const upload = await request.post('/api/files?name=internal-stale.json', {
    headers: analyst,
    data: input,
  });
  expect(upload.status()).toBe(202);
  const { hash } = (await upload.json()) as { hash: string };
  await expect
    .poll(
      async () => {
        const receipts = (await (
          await request.get('/api/receipts', { headers: analyst })
        ).json()) as { hash: string; accepted: number }[];
        return receipts.find((receipt) => receipt.hash === hash)?.accepted;
      },
      { timeout: 120_000 },
    )
    .toBe(1);

  const comparison = await request.post('/api/runs', {
    headers: analyst,
    data: { businessDate: date },
  });
  expect(comparison.ok(), await comparison.text()).toBeTruthy();
  const run = (await comparison.json()) as { id: number };
  const breaks = (await (
    await request.get(`/api/runs/${run.id}/breaks`, { headers: analyst })
  ).json()) as { id: number; externalId: string; version: string }[];
  const item = breaks.find((row) => row.externalId === id)!;

  await page.goto('/');
  const open = page.getByRole('button', { name: id, exact: true });
  await open.click();
  const details = page.getByRole('region', { name: 'Break details' });
  const action = details.getByLabel('Workflow action');
  const note = details.getByLabel('Note');
  const apply = details.getByRole('button', { name: 'Apply action' });
  await action.selectOption('Resolve');
  await note.fill('Verified the source record.');

  const intervening = await request.post(`/api/breaks/${item.id}/actions`, {
    headers: admin,
    data: { action: 'Assign', version: item.version, assignee: 'Casey' },
  });
  expect(intervening.ok(), await intervening.text()).toBeTruthy();
  await apply.click();
  await expect(page.getByRole('alert')).toContainText('The break changed. Reload it and retry.');

  await open.click();
  await expect(details.getByText('Assigned', { exact: true })).toBeVisible();
  await action.selectOption('Resolve');
  await note.fill('Verified the source record.');
  await apply.click();
  await expect(details.getByText('Resolved', { exact: true })).toBeVisible();
  await expect(details.getByText('Verified the source record.')).toHaveCount(1);
});
