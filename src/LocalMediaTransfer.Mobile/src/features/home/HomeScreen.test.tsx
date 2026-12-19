import React from 'react';
import { fireEvent, render } from '@testing-library/react-native';

import HomeScreen from './HomeScreen';

jest.mock('@expo/vector-icons', () => {
  const React = require('react');
  return { Ionicons: () => <></> };
}, { virtual: true });

jest.mock('expo-haptics', () => ({
  impactAsync: jest.fn().mockResolvedValue(undefined),
  ImpactFeedbackStyle: { Light: 'light', Medium: 'medium' },
}), { virtual: true });

jest.mock('@/api/ApiClient', () => ({
  api: { url: 'https://receiver.local:8443' },
}));

jest.mock('@/services/NativeCapabilities', () => ({
  expectedServerEnvironment: jest.fn(() => 'production'),
}));

jest.mock('react-native-safe-area-context', () => ({
  SafeAreaProvider: ({ children }: { children: React.ReactNode }) => children,
  SafeAreaView: ({ children }: { children: React.ReactNode }) => children,
}));

describe('HomeScreen', () => {
  it('opens the selected source and disables Files when the receiver cannot send securely', () => {
    const onOpenPicker = jest.fn();
    const onOpenFiles = jest.fn();
    const props = {
      isConnected: true,
      connectionSecurity: { mode: 'https' as const, certificateVerified: true },
      connectionHealthStatus: 'connected' as const,
      history: [],
      historyLoading: false,
      historyError: null,
      onRetryHistory: jest.fn(),
      onOpenPicker, onOpenFiles,
      filesAvailable: true,
      onOpenConnect: jest.fn(), onOpenHistory: jest.fn(), onRetryConnection: jest.fn(),
    };
    const screen = render(<HomeScreen {...props} filesConnected />);
    fireEvent.press(screen.getByRole('button', { name: 'Photos' }));
    fireEvent.press(screen.getByRole('button', { name: 'Files' }));
    expect(onOpenPicker).toHaveBeenCalledTimes(1);
    expect(onOpenFiles).toHaveBeenCalledTimes(1);
    screen.rerender(<HomeScreen {...props} filesConnected={false} />);
    expect(screen.getByRole('button', { name: 'Files' }).props.accessibilityState.disabled).toBe(true);
    fireEvent.press(screen.getByRole('button', { name: 'Files' }));
    expect(onOpenFiles).toHaveBeenCalledTimes(1);
  });

  it('keeps recent receiver activity compact and opens its details', () => {
    const screen = render(
      <HomeScreen
        isConnected
        connectionSecurity={{ mode: 'https', certificateVerified: true, tlsVersion: 'TLS 1.3' }}
        connectionHealthStatus="connected"
        history={[
          {
            sessionId: 'skipped-session',
            completedAt: '2026-09-12T10:30:00Z',
            selectedAssets: 1,
            expandedFiles: 1,
            uploadedFiles: 0,
            skippedFiles: 1,
            failedFiles: 0,
            completionStatus: 'completed',
          },
          {
            sessionId: 'recent-session',
            completedAt: '2026-09-12T09:30:00Z',
            selectedAssets: 2,
            expandedFiles: 3,
            uploadedFiles: 2,
            skippedFiles: 1,
            failedFiles: 0,
            uploadedBytes: 3_000,
            totalDurationMs: 90_000,
            completionStatus: 'completed',
          },
        ]}
        historyLoading={false}
        historyError={null}
        onRetryHistory={jest.fn()}
        onOpenPicker={jest.fn()}
        onOpenConnect={jest.fn()}
        onOpenHistory={jest.fn()}
        onRetryConnection={jest.fn()}
      />,
    );

    expect(screen.queryByText('Ready to Send')).toBeNull();
    expect(screen.getByText('Skipped')).toBeTruthy();
    expect(screen.getByText('1 duplicate skipped')).toBeTruthy();
    expect(screen.queryByText('Skipped duplicates')).toBeNull();
    expect(screen.getByText(/1 file ·/)).toBeTruthy();
    fireEvent.press(screen.getByLabelText(/^Completed\./));
    expect(screen.getByText('Transfer Details')).toBeTruthy();
    expect(screen.getByText('1m 30s')).toBeTruthy();
  });

  it('shows a retry instead of an empty state when the first history load fails', () => {
    const onRetryHistory = jest.fn();
    const screen = render(<HomeScreen
      isConnected connectionSecurity={{ mode: 'https', certificateVerified: true, tlsVersion: 'TLS 1.3' }}
      connectionHealthStatus="connected" history={[]} historyLoading={false}
      historyError="Request failed" onRetryHistory={onRetryHistory}
      onOpenPicker={jest.fn()} onOpenConnect={jest.fn()} onOpenHistory={jest.fn()} onRetryConnection={jest.fn()}
    />);
    expect(screen.getByText('Could not load receiver history.')).toBeTruthy();
    expect(screen.queryByText('Completed transfers will appear here.')).toBeNull();
    fireEvent.press(screen.getByLabelText('Retry loading receiver history'));
    expect(onRetryHistory).toHaveBeenCalledTimes(1);
  });

  it('keeps stale history visible after a failed refresh', () => {
    const screen = render(<HomeScreen
      isConnected connectionSecurity={{ mode: 'https', certificateVerified: true, tlsVersion: 'TLS 1.3' }}
      connectionHealthStatus="connected"
      history={[{ sessionId: 'old', completedAt: '2026-09-12T10:30:00Z', selectedAssets: 1,
        expandedFiles: 1, uploadedFiles: 1, skippedFiles: 0, failedFiles: 0, completionStatus: 'completed' }]}
      historyLoading={false} historyError="Request failed" onRetryHistory={jest.fn()}
      onOpenPicker={jest.fn()} onOpenConnect={jest.fn()} onOpenHistory={jest.fn()} onRetryConnection={jest.fn()}
    />);
    expect(screen.getByText('Recent activity may be out of date.')).toBeTruthy();
    expect(screen.getByLabelText(/^Completed\./)).toBeTruthy();
  });
});
