import React from 'react';
import { fireEvent, render, waitFor } from '@testing-library/react-native';

import SettingsScreen from './SettingsScreen';
import { developerReportsAvailable, exportDiagnosticReport, exportAllDiagnosticReports, exportSelectedDiagnosticReports, listDiagnosticReports } from '@/services/diagnostics/DiagnosticStore';
import { sendDeveloperReportsToWindows } from '@/services/diagnostics/DeveloperReportDelivery';

jest.mock('@expo/vector-icons', () => {
  const React = require('react');
  return { Ionicons: () => <></> };
}, { virtual: true });

jest.mock('@/services/diagnostics/DiagnosticStore', () => ({
  DEVELOPER_REPORT_LIMIT: 25,
  developerReportsAvailable: jest.fn().mockReturnValue(false),
  listDiagnosticReports: jest.fn().mockResolvedValue([]),
  exportDiagnosticReport: jest.fn().mockResolvedValue(false),
  exportAllDiagnosticReports: jest.fn().mockResolvedValue(false),
  exportSelectedDiagnosticReports: jest.fn().mockResolvedValue(true),
}));
jest.mock('@/services/diagnostics/DeveloperReportDelivery', () => ({
  sendDeveloperReportsToWindows: jest.fn().mockResolvedValue(1),
}));

describe('SettingsScreen', () => {
  it('shows only implemented settings and updates the transfer preparation mode', async () => {
    const onPreparationModeChange = jest.fn();
    const screen = render(
      <SettingsScreen
        isConnected={false}
        connectionSecurity={{ mode: 'disconnected', certificateVerified: false }}
        nativeHttpsAvailable
        nearbyDiscoveryEnabled={false}
        allowInsecureHttp={false}
        preparationMode="prepare-first"
        skipExactDuplicates
        includeAdditionalMediaComponents={false}
        onNearbyDiscoveryChange={jest.fn()}
        onAllowInsecureHttpChange={jest.fn()}
        onExplainUnencryptedHttp={jest.fn()}
        onPreparationModeChange={onPreparationModeChange}
        onSkipExactDuplicatesChange={jest.fn()}
        onIncludeAdditionalMediaComponentsChange={jest.fn()}
      />,
    );

    await waitFor(() => expect(screen.getByText('No diagnostic reports are available.')).toBeTruthy());
    expect(screen.queryByText('Developer Reports')).toBeNull();
    expect(screen.getByText('No Cloud Required')).toBeTruthy();
    expect(screen.getByText('Files transfer directly to your receiver without cloud storage.')).toBeTruthy();
    fireEvent(screen.getByLabelText('Transfer While Preparing'), 'valueChange', true);
    expect(onPreparationModeChange).toHaveBeenCalledWith('streaming');

    for (const unsupported of ['Auto-reconnect to Trusted Receiver', 'Save Transfer History', 'Keep Screen Awake During Transfer', 'Browser Compatibility Mode']) {
      expect(screen.queryByText(unsupported)).toBeNull();
    }
  });
});

const settingsProps = {
 isConnected: false, connectionSecurity: { mode: 'disconnected' as const, certificateVerified: false },
 nativeHttpsAvailable: true, nearbyDiscoveryEnabled: false, allowInsecureHttp: false,
 preparationMode: 'prepare-first' as const, skipExactDuplicates: true, includeAdditionalMediaComponents: false,
 onNearbyDiscoveryChange: jest.fn(), onAllowInsecureHttpChange: jest.fn(), onExplainUnencryptedHttp: jest.fn(),
 onPreparationModeChange: jest.fn(), onSkipExactDuplicatesChange: jest.fn(), onIncludeAdditionalMediaComponentsChange: jest.fn(),
};

it('opens diagnostic exports only from the dedicated share icons', async () => {
 jest.clearAllMocks();
 jest.mocked(listDiagnosticReports).mockResolvedValueOnce([{ path: 'file://fixture-report', schemaVersion: 1, startedAt: 1, completionStatus: 'mixed', selectedAssets: 3, selectedFiles: 3, environment: 'test',
   outcomes: { uploaded: 1, skipped: 1, failed: 1 } }]);
 jest.mocked(exportDiagnosticReport).mockResolvedValue(true);
 jest.mocked(exportAllDiagnosticReports).mockResolvedValue(true);
 const screen = render(<SettingsScreen {...settingsProps} />);
 const share = await screen.findByRole('button', { name: 'Export diagnostic transfer 1' });
 expect(screen.getByText('3 selected · TEST')).toBeTruthy();
 expect(screen.getByText('Completed with issues')).toBeTruthy();
 fireEvent.press(screen.getByText('1 uploaded · 1 skipped · 1 failed'));
 fireEvent.press(screen.getByTestId('diagnostic-report-row-0'));
 fireEvent.press(screen.getByText('Export all available reports'));
 fireEvent.press(screen.getByTestId('diagnostic-export-all-row'));
 expect(exportDiagnosticReport).not.toHaveBeenCalled();
 expect(exportAllDiagnosticReports).not.toHaveBeenCalled();
 expect(share).toHaveStyle({ width: 44, height: 44 });
 fireEvent.press(share);
 expect(exportDiagnosticReport).toHaveBeenCalledWith('file://fixture-report');
 await waitFor(() => expect(screen.getByRole('button', { name: 'Export all transfer diagnostics' })).toBeEnabled());
 fireEvent.press(screen.getByRole('button', { name: 'Export all transfer diagnostics' }));
 await waitFor(() => expect(exportAllDiagnosticReports).toHaveBeenCalledTimes(1));
});

it('shows extended Development history and only shares the selected rows', async () => {
 jest.mocked(developerReportsAvailable).mockReturnValue(true);
 try {
   jest.mocked(listDiagnosticReports).mockResolvedValueOnce(Array.from({ length: 6 }, (_, index) => ({
     path: `file://report-${index}`, schemaVersion: 6, startedAt: index, completionStatus: 'completed',
     completedAt: index + 10, selectedAssets: 1, selectedFiles: 1, environment: 'test',
   })));
   const onRunDeveloperFilesCheck = jest.fn();
   const screen = render(<SettingsScreen {...settingsProps} isConnected
     connectionSecurity={{ mode: 'https', certificateVerified: true }} onRunDeveloperFilesCheck={onRunDeveloperFilesCheck} />);
   await screen.findByText('Developer Reports');
   await screen.findByText(/6 saved/);
   fireEvent.press(screen.getByRole('button', { name: 'Run Files check' }));
   expect(onRunDeveloperFilesCheck).toHaveBeenCalledTimes(1);
   const shareSelected = screen.getByRole('button', { name: 'Share selected reports' });
   expect(shareSelected).toBeDisabled();
   fireEvent.press(screen.getByRole('checkbox', { name: 'Select diagnostic transfer 2' }));
   fireEvent.press(screen.getByRole('checkbox', { name: 'Select diagnostic transfer 6' }));
   expect(screen.getByText('2 selected')).toBeTruthy();
   fireEvent.press(shareSelected);
   await waitFor(() => expect(exportSelectedDiagnosticReports).toHaveBeenCalledWith(['file://report-1', 'file://report-5']));
   const sendSelected = screen.getByRole('button', { name: 'Send selected to Windows' });
   await waitFor(() => expect(sendSelected).toBeEnabled());
   fireEvent.press(sendSelected);
   await screen.findByText(/1 of 2 reports confirmed by Windows/);
   expect(sendDeveloperReportsToWindows).toHaveBeenCalledWith(['file://report-1', 'file://report-5']);
 } finally {
   jest.mocked(developerReportsAvailable).mockReturnValue(false);
 }
});
it('keeps the export-all icon disabled when reports are empty', async () => {
 jest.clearAllMocks();
 jest.mocked(listDiagnosticReports).mockResolvedValueOnce([]);
 const screen = render(<SettingsScreen {...settingsProps} />);
 await screen.findByText('No diagnostic reports are available.');
 const button = screen.getByRole('button', { name: 'Export all transfer diagnostics' });
 expect(button).toBeDisabled();
 fireEvent.press(button);
 expect(exportAllDiagnosticReports).not.toHaveBeenCalled();
});
