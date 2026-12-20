import { act, renderHook } from '@testing-library/react-native';

import { api } from '@/api/ApiClient';
import { nativeCapabilities } from '@/services/NativeCapabilities';
import type { DocumentAsset } from '@/services/upload/TransferAsset';
import type { ScreenState } from '../types';
import { useFileSelection } from './useFileSelection';

jest.mock('@/api/ApiClient', () => ({
  api: { url: 'https://receiver.local:8443', connectionRevision: 1 },
}));
jest.mock('@/services/NativeCapabilities', () => ({
  nativeCapabilities: {
    filesAvailable: true,
    pickDocuments: jest.fn(),
    clearDocuments: jest.fn().mockResolvedValue(undefined),
  },
}));

const files: DocumentAsset[] = [
  { id: 'one', type: 'file', filename: 'one.pdf' },
  { id: 'two', type: 'file', filename: 'two.zip' },
];

function setup() {
  const callbacks = { onReview: jest.fn(), onHome: jest.fn(), onSend: jest.fn(), onError: jest.fn() };
  const hook = renderHook(
    (props: { screen: ScreenState; canSend: boolean }) => useFileSelection({ ...props, ...callbacks }),
    { initialProps: { screen: 'home', canSend: true } },
  );
  return { ...hook, ...callbacks };
}

beforeEach(() => {
  jest.clearAllMocks();
  Object.defineProperty(api, 'connectionRevision', { value: 1, configurable: true });
  jest.mocked(nativeCapabilities.pickDocuments).mockResolvedValue({ status: 'selected', items: files });
});

it('opens once, requires Send, and releases removed items while retaining review on connection loss', async () => {
  const hook = setup();
  await act(async () => {
    await Promise.all([hook.result.current.open(), hook.result.current.open()]);
  });
  expect(nativeCapabilities.pickDocuments).toHaveBeenCalledTimes(1);
  expect(hook.onSend).not.toHaveBeenCalled();
  hook.rerender({ screen: 'file-review', canSend: false });

  act(() => {
    hook.result.current.remove('one');
    hook.result.current.send();
  });
  expect(hook.result.current.review?.files).toEqual([files[1]]);
  expect(nativeCapabilities.clearDocuments).toHaveBeenCalledWith(['one']);
  expect(hook.onSend).not.toHaveBeenCalled();

  hook.rerender({ screen: 'file-review', canSend: true });
  act(() => hook.result.current.send());
  expect(hook.onSend).toHaveBeenCalledWith([files[1]]);
});

it('discards the selection if the receiver changes', async () => {
  const hook = setup();
  await act(async () => hook.result.current.open());
  Object.defineProperty(api, 'connectionRevision', { value: 2, configurable: true });
  hook.rerender({ screen: 'file-review', canSend: true });
  act(() => hook.result.current.send());
  expect(hook.onSend).not.toHaveBeenCalled();
  expect(nativeCapabilities.clearDocuments).toHaveBeenCalledWith(['one', 'two']);
  expect(hook.onHome).toHaveBeenCalledTimes(1);
});

it('starts the Developer Files check from Settings on the selected receiver', async () => {
  const hook = setup();
  hook.rerender({ screen: 'settings', canSend: true });
  await act(async () => hook.result.current.open(true));
  expect(hook.onSend).toHaveBeenCalledWith(files, 1);
  expect(hook.onReview).not.toHaveBeenCalled();
  expect(nativeCapabilities.clearDocuments).not.toHaveBeenCalled();
});

it('drops a Developer picker result when the Windows connection has changed', async () => {
  jest.mocked(nativeCapabilities.pickDocuments).mockImplementationOnce(async () => {
    Object.defineProperty(api, 'connectionRevision', { value: 2, configurable: true });
    return { status: 'selected', items: files };
  });
  const hook = setup();
  hook.rerender({ screen: 'settings', canSend: true });
  await act(async () => hook.result.current.open(true));
  expect(hook.onSend).not.toHaveBeenCalled();
  expect(nativeCapabilities.clearDocuments).toHaveBeenCalledWith(['one', 'two']);
});

it('stays on Home on picker cancellation and reports an overflow without starting a review', async () => {
  jest.mocked(nativeCapabilities.pickDocuments)
    .mockResolvedValueOnce({ status: 'cancelled', items: [] })
    .mockResolvedValueOnce({ status: 'too-many', items: [] });
  const hook = setup();
  await act(async () => hook.result.current.open());
  expect(hook.onError).not.toHaveBeenCalled();
  await act(async () => hook.result.current.open());
  expect(hook.onError).toHaveBeenCalledWith('Too many files', expect.stringContaining('1,000'));
  expect(hook.onReview).not.toHaveBeenCalled();
});

it('adds to the current review and preserves it on picker cancellation or overflow', async () => {
  const addition = { id: 'three', type: 'file' as const, filename: 'three.pdf' };
  jest.mocked(nativeCapabilities.pickDocuments)
    .mockResolvedValueOnce({ status: 'selected', items: [files[0]] })
    .mockResolvedValueOnce({ status: 'selected', items: [addition] })
    .mockResolvedValueOnce({ status: 'cancelled', items: [] })
    .mockResolvedValueOnce({ status: 'too-many', items: [] });
  const hook = setup();
  await act(async () => hook.result.current.open());
  hook.rerender({ screen: 'file-review', canSend: false });
  await act(async () => hook.result.current.open());
  await act(async () => hook.result.current.open());
  await act(async () => hook.result.current.open());

  expect(nativeCapabilities.pickDocuments).toHaveBeenNthCalledWith(2, ['one']);
  expect(nativeCapabilities.pickDocuments).toHaveBeenNthCalledWith(3, ['one', 'three']);
  expect(hook.result.current.review?.files).toEqual([files[0], addition]);
  expect(hook.onReview).toHaveBeenCalledTimes(1);
  expect(hook.onError).toHaveBeenCalledWith('Too many files', expect.stringContaining('kept'));
  expect(nativeCapabilities.clearDocuments).not.toHaveBeenCalled();
});

it('blocks a known empty file, retries only failed handles, and releases them when review ends', async () => {
  const hook = setup();
  await act(async () => hook.result.current.open());
  hook.rerender({ screen: 'file-review', canSend: true });

  act(() => {
    hook.result.current.recordSize('one', 0);
    hook.result.current.send();
  });
  expect(hook.onSend).not.toHaveBeenCalled();

  act(() => {
    hook.result.current.recordSize('one', 12);
    hook.result.current.send();
  });
  expect(hook.onSend).toHaveBeenCalledTimes(1);
  hook.rerender({ screen: 'transfer', canSend: true });
  expect(nativeCapabilities.clearDocuments).not.toHaveBeenCalled();

  act(() => hook.result.current.retryFailed(['two', 'unknown']));
  expect(hook.result.current.review?.files).toEqual([{ ...files[1], verifyPreviousVersion: true }]);
  expect(nativeCapabilities.clearDocuments).toHaveBeenCalledWith(['one']);
  hook.rerender({ screen: 'file-review', canSend: true });
  act(() => hook.result.current.cancel());
  expect(nativeCapabilities.clearDocuments).toHaveBeenLastCalledWith(['two']);
});
