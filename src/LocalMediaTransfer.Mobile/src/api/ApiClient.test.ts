import { ApiClient } from './ApiClient';
import { nativeCapabilities } from '@/services/NativeCapabilities';

describe('ApiClient dashboard contracts', () => {
  afterEach(() => jest.restoreAllMocks());

  it('keeps a Files review valid only for the same connection identity', () => {
    const address = 'https://receiver.example:8443';
    const client = new ApiClient(address, 'first-credential', 'production');
    const originalRevision = client.connectionRevision;

    client.setConfig(address + '/', 'first-credential');
    expect(client.connectionRevision).toBe(originalRevision);

    client.setConfig(address, 'second-credential');
    const newCredentialRevision = client.connectionRevision;
    expect(newCredentialRevision).toBeGreaterThan(originalRevision);

    client.setConfig('https://replacement.example:8443', 'second-credential');
    expect(client.connectionRevision).toBeGreaterThan(newCredentialRevision);
  });

  it('sends diagnostics only to the captured TEST HTTPS receiver', async () => {
    const address = 'https://receiver.example:8443';
    const secure = new ApiClient(address, 'test-credential', 'test');
    const production = new ApiClient(address, 'test-credential', 'production');
    const plain = new ApiClient('http://receiver.example:8080', 'test-credential', 'test');
    const nativeRequest = jest.spyOn(nativeCapabilities, 'request')
      .mockResolvedValue({ status: 201, headers: {}, body: '{"saved":true}', certificateVerified: true });
    const pinnedHttps = jest.replaceProperty(nativeCapabilities.capabilities, 'pinnedHttps', true);
    try {
      await expect(production.sendDeveloperReport('{}', production.connectionRevision)).resolves.toBe(false);
      await expect(plain.sendDeveloperReport('{}', plain.connectionRevision)).resolves.toBe(false);
      const revision = secure.connectionRevision;
      await expect(secure.sendDeveloperReport('{}', revision)).resolves.toBe(true);
      secure.setConfig('https://replacement.example:8443', 'other-credential');
      await expect(secure.sendDeveloperReport('{}', revision)).resolves.toBe(false);
      expect(nativeRequest).toHaveBeenCalledTimes(1);
      expect(nativeRequest).toHaveBeenCalledWith(expect.objectContaining({
        url: address + '/developer_report', method: 'POST', body: '{}',
      }), expect.anything());
    } finally {
      pinnedHttps.restore();
    }
  });

  it('clears only this phone’s results without a network request', async () => {
    const fetchMock = jest.spyOn(global, 'fetch').mockResolvedValue({ ok: true } as Response);
    const client = new ApiClient('http://192.168.1.2:8080', 'secret', 'production');

    await client.clearHistory();

    expect(fetchMock).not.toHaveBeenCalled();
  });

  it('requests authenticated cleanup for a cancelled iOS upload session', async () => {
    const fetchMock = jest.spyOn(global, 'fetch').mockResolvedValue({ ok: true } as Response);
    const client = new ApiClient('http://192.168.1.2:8080', 'secret', 'production');

    await client.cancelUploadSession('ios-1700000000000');

    expect(fetchMock).toHaveBeenCalledWith(
      'http://192.168.1.2:8080/upload_session/cancel',
      expect.objectContaining({
        method: 'POST',
        headers: expect.objectContaining({ 'X-Upload-Token': 'secret' }),
        body: JSON.stringify({ sessionId: 'ios-1700000000000' }),
      }),
    );
  });

  it('sends authenticated iPhone failure telemetry without throwing', async () => {
    const fetchMock = jest.spyOn(global, 'fetch').mockResolvedValue({ ok: true } as Response);
    const client = new ApiClient('http://192.168.1.2:8080', 'secret', 'production');

    await client.logClientEvent('ERROR', 'transfer_failed', 'Upload failed', { failedFiles: 4 });

    expect(fetchMock).toHaveBeenCalledWith('http://192.168.1.2:8080/client_log', expect.objectContaining({
      method: 'POST',
      headers: expect.objectContaining({ 'X-Upload-Token': 'secret' }),
    }));
  });

  it('reports a session-scoped decimal byte rate without making telemetry fatal', async () => {
    const fetchMock = jest.spyOn(global, 'fetch').mockRejectedValue(new Error('offline'));
    const client = new ApiClient('http://192.168.1.2:8080', 'secret', 'production');

    await expect(client.reportClientSpeed('ios-session-1', 19_500_000)).resolves.toBeUndefined();

    expect(fetchMock).toHaveBeenCalledWith(
      'http://192.168.1.2:8080/client_metrics',
      expect.objectContaining({
        method: 'POST',
        body: JSON.stringify({ sessionId: 'ios-session-1', bytesPerSecond: 19_500_000 }),
      }),
    );
  });

  it('invalidates a saved connection when the server rejects its token', async () => {
    jest.spyOn(global, 'fetch').mockResolvedValue({
      ok: false,
      status: 401,
      statusText: 'Unauthorized',
      text: jest.fn().mockResolvedValue('{"error":"Unauthorized"}'),
    } as unknown as Response);
    const client = new ApiClient('http://192.168.1.2:8080', 'expired-token', 'production');
    const onUnauthorized = jest.fn();
    client.setAuthenticationFailureHandler(onUnauthorized);

    await expect(client.cancelUploadSession("ios-session")).rejects.toMatchObject({ status: 401 });
    expect(onUnauthorized).toHaveBeenCalledTimes(1);
  });

  it('keeps only this phone’s submitted results for the current connection', async () => {
    const fetchMock = jest.spyOn(global, 'fetch').mockResolvedValue({ ok: true } as Response);
    const client = new ApiClient('http://receiver', 'session', 'production');
    const payload = {
      sessionId: 'one', completedAt: 1, completionStatus: 'cancelled', files: [], retries: 2,
      selectedFiles: 1, uploadedFiles: 0, skippedFiles: 0, failedFiles: 0,
      selectedBytes: 10, selectedMediaBytes: 10, additionalComponentsBytes: 0,
      selectedMediaFiles: 1, additionalComponentsFiles: 0, uploadedBytes: 0,
      skippedBytes: 0, avoidedBytes: 0, finalizationDuplicateBytes: 0,
      checkDurationMs: 1, uploadDurationMs: 0, totalDurationMs: 1, averageSpeedMBps: 0, peakSpeedMBps: 0,
    } satisfies import('./types').TransferHistoryPayload;
    await client.transferHistory(payload);
    expect(await client.getHistory()).toEqual([payload]);
    client.setConfig('https://another', 'other');
    expect(await client.getHistory()).toEqual([]);
    expect(fetchMock).toHaveBeenCalledTimes(1);
  });

  it('does not treat pairing request denial as a saved-credential auth failure', async () => {
    jest.spyOn(global, 'fetch').mockResolvedValue({
      ok: false,
      status: 403,
      json: jest.fn().mockResolvedValue({ status: 'denied', environment: 'production' }),
    } as unknown as Response);
    const client = new ApiClient('http://192.168.1.2:8080', 'qr-token', 'production');
    const onUnauthorized = jest.fn();
    client.setAuthenticationFailureHandler(onUnauthorized);

    await expect(client.requestPairing('http://192.168.1.2:8080', 'device-id', 'iPhone', 'credential')).resolves.toBe('denied');
    expect(onUnauthorized).not.toHaveBeenCalled();
  });

  it('treats a full receiver pairing queue as a denial without saving trust', async () => {
    jest.spyOn(global, 'fetch').mockResolvedValue({
      ok: false,
      status: 429,
      json: jest.fn().mockResolvedValue({
        status: 'denied', error: 'pairing approval queue full', environment: 'production',
      }),
    } as unknown as Response);
    const client = new ApiClient('http://192.168.1.2:8080', 'qr-token', 'production');
    const onUnauthorized = jest.fn();
    client.setAuthenticationFailureHandler(onUnauthorized);

    await expect(client.requestPairing('http://192.168.1.2:8080',
      'device-id', 'iPhone', 'credential')).resolves.toBe('denied');
    expect(onUnauthorized).not.toHaveBeenCalled();
  });

  it('does not treat pairing status denial as a saved-credential auth failure', async () => {
    jest.spyOn(global, 'fetch').mockResolvedValue({
      ok: false,
      status: 403,
      json: jest.fn().mockResolvedValue({ status: 'denied', environment: 'production' }),
    } as unknown as Response);
    const client = new ApiClient('http://192.168.1.2:8080', 'qr-token', 'production');
    const onUnauthorized = jest.fn();
    client.setAuthenticationFailureHandler(onUnauthorized);

    await expect(client.pairingStatus('http://192.168.1.2:8080', 'device-id', 'credential')).resolves.toBe('denied');
    expect(onUnauthorized).not.toHaveBeenCalled();
  });

  it('can suppress unauthorized notifications during QR token validation', async () => {
    jest.spyOn(global, 'fetch')
      .mockResolvedValueOnce({
        ok: true,
        status: 200,
        json: jest.fn().mockResolvedValue({ status: 'ok', version: '2.0.1', environment: 'production' }),
      } as unknown as Response)
      .mockResolvedValueOnce({
        ok: false,
        status: 403,
      } as unknown as Response);
    const client = new ApiClient('http://192.168.1.2:8080', 'qr-token', 'production');
    const onUnauthorized = jest.fn();
    client.setAuthenticationFailureHandler(onUnauthorized);

    await expect(client.pingServer({ notifyUnauthorized: false })).resolves.toBe(false);
    expect(onUnauthorized).not.toHaveBeenCalled();
  });

  it('does not report connected when a replacement server rejects the saved token', async () => {
    const fetchMock = jest.spyOn(global, 'fetch')
      .mockResolvedValueOnce({
        ok: true,
        status: 200,
        json: jest.fn().mockResolvedValue({ status: 'ok', version: '2.0.1', environment: 'production' }),
      } as unknown as Response)
      .mockResolvedValueOnce({
        ok: false,
        status: 403,
      } as unknown as Response);
    const client = new ApiClient('http://192.168.1.2:8080', 'stale-token', 'production');
    const onUnauthorized = jest.fn();
    client.setAuthenticationFailureHandler(onUnauthorized);

    await expect(client.pingServer()).resolves.toBe(false);
    expect(fetchMock).toHaveBeenNthCalledWith(2, 'http://192.168.1.2:8080/verify_token', expect.objectContaining({
      method: 'POST',
      headers: expect.objectContaining({ 'X-Upload-Token': 'stale-token' }),
    }));
    expect(onUnauthorized).toHaveBeenCalledTimes(1);
  });

  it('rejects a healthy server from the wrong environment before token verification', async () => {
    const fetchMock = jest.spyOn(global, 'fetch').mockResolvedValue({
      ok: true,
      status: 200,
      json: jest.fn().mockResolvedValue({ status: 'ok', version: '2.0.1', environment: 'test' }),
    } as unknown as Response);
    const client = new ApiClient('http://192.168.1.2:18080', 'token', 'production');

    await expect(client.pingServer()).resolves.toBe(false);
    expect(client.connectionError).toContain('expects the production desktop environment');
    expect(fetchMock).toHaveBeenCalledTimes(1);
  });

  it('rejects legacy health responses that omit environment identity', async () => {
    jest.spyOn(global, 'fetch').mockResolvedValue({
      ok: true,
      status: 200,
      json: jest.fn().mockResolvedValue({ status: 'ok', version: '2.0.1' }),
    } as unknown as Response);
    const client = new ApiClient('http://192.168.1.2:8080', '', 'production');

    await expect(client.pingServer()).resolves.toBe(false);
    expect(client.connectionError).toContain('does not report an environment identity');
  });
});
