import { api } from '@/api/ApiClient';
import { developerReportsAvailable, diagnosticReportPath, readFinishedDeveloperReport } from './DiagnosticStorage';

export async function sendDeveloperReportsToWindows(
  paths: readonly string[],
  connectionRevision = api.connectionRevision,
): Promise<number> {
  if (!developerReportsAvailable()) return 0;
  let sent = 0;
  for (const path of new Set(paths)) {
    if (connectionRevision !== api.connectionRevision) break;
    try {
      const body = await readFinishedDeveloperReport(path);
      if (body && await api.sendDeveloperReport(body, connectionRevision)) sent += 1;
    } catch {
      // Keep the original report available for manual retry.
    }
  }
  return sent;
}

export async function sendDeveloperCheckReport(sessionRef: string, connectionRevision: number): Promise<boolean> {
  return await sendDeveloperReportsToWindows([diagnosticReportPath(sessionRef)], connectionRevision) === 1;
}
