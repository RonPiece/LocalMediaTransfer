import { DiagnosticExportButton } from './DiagnosticExportButton';
import React from 'react';
import { UiPreviewEntry, useUiPreview } from '@lmt/ui-preview';
import { Alert, Linking, Platform, ScrollView, Text, TouchableOpacity, View } from 'react-native';
import { Ionicons } from '@expo/vector-icons';
import { SafeAreaView } from 'react-native-safe-area-context';

import { api } from '@/api/ApiClient';
import { ConnectionSecurityState } from '@/app/types';
import { Divider, ScreenHeader, SecondaryButton, SegmentedControl, SettingRow, StatusBadge } from '@/components/ui';
import { expectedServerEnvironment } from '@/services/NativeCapabilities';
import {
  DiagnosticReportSummary,
  DEVELOPER_REPORT_LIMIT,
  developerReportsAvailable,
  exportAllDiagnosticReports,
  exportDiagnosticReport,
  exportSelectedDiagnosticReports,
  listDiagnosticReports,
} from '@/services/diagnostics/DiagnosticStore';
import { PreparationMode } from '@/services/upload/types';
import { useAppearancePreference, useThemePalette } from '@/theme';
import { MOBILE_APP_VERSION } from '@/version';
import { sendDeveloperReportsToWindows } from '@/services/diagnostics/DeveloperReportDelivery';

const diagnosticStatus = {
  running: { label: 'No final result', tone: 'neutral' },
  completed: { label: 'Completed', tone: 'success' },
  mixed: { label: 'Completed with issues', tone: 'warning' },
  cancelled: { label: 'Canceled', tone: 'neutral' },
  fatal: { label: 'Failed', tone: 'error' },
} as const satisfies Record<DiagnosticReportSummary['completionStatus'], {
  label: string;
  tone: React.ComponentProps<typeof StatusBadge>['tone'];
}>;

function SettingsGroup({ children }: { children: React.ReactNode }) {
  return <View className="rounded-[18px] bg-surface dark:bg-surface-dark border border-border dark:border-border-dark overflow-hidden">{children}</View>;
}

function SectionTitle({ children }: { children: React.ReactNode }) {
  return <Text className="text-[19px] font-bold text-on-surface dark:text-on-surface-dark mt-6 mb-2 px-1">{children}</Text>;
}

function InfoRow({ icon, title, detail, badge }: { icon: React.ComponentProps<typeof Ionicons>['name']; title: string; detail: string; badge?: React.ReactNode }) {
  const palette = useThemePalette();
  return (
    <View className="px-4 py-3 flex-row items-center min-h-[64px]">
      <View className="w-9 h-9 rounded-lg bg-primary-soft dark:bg-primary-soft-dark items-center justify-center mr-3">
        <Ionicons name={icon} size={20} color={palette.primary} />
      </View>
      <View className="flex-1 mr-2">
        <Text className="text-[16px] text-on-surface dark:text-on-surface-dark">{title}</Text>
        <Text className="text-[12px] leading-4 text-on-surface-variant dark:text-on-surface-variant-dark mt-0.5">{detail}</Text>
      </View>
      {badge}
    </View>
  );
}

export default function SettingsScreen({
  isConnected,
  connectionSecurity,
  nativeHttpsAvailable,
  nearbyDiscoveryEnabled,
  allowInsecureHttp,
  preparationMode,
  skipExactDuplicates,
  includeAdditionalMediaComponents,
  onNearbyDiscoveryChange,
  onAllowInsecureHttpChange,
  onExplainUnencryptedHttp,
  onPreparationModeChange,
  onSkipExactDuplicatesChange,
  onIncludeAdditionalMediaComponentsChange,
  onRunDeveloperFilesCheck,
  isPickingDeveloperFiles = false,
}: {
  isConnected: boolean;
  connectionSecurity: ConnectionSecurityState;
  nativeHttpsAvailable: boolean;
  nearbyDiscoveryEnabled: boolean;
  allowInsecureHttp: boolean;
  preparationMode: PreparationMode;
  skipExactDuplicates: boolean;
  includeAdditionalMediaComponents: boolean;
  onNearbyDiscoveryChange: (enabled: boolean) => void;
  onAllowInsecureHttpChange: (enabled: boolean) => void;
  onExplainUnencryptedHttp: () => void;
  onPreparationModeChange: (mode: PreparationMode) => void;
  onSkipExactDuplicatesChange: (enabled: boolean) => void;
  onIncludeAdditionalMediaComponentsChange: (enabled: boolean) => void;
  onRunDeveloperFilesCheck?: () => void;
  isPickingDeveloperFiles?: boolean;
}) {
  const palette = useThemePalette();
  const { preference, setPreference } = useAppearancePreference();
  const { diagnostics, openProjectLink, serverVersion } = useUiPreview();
  const showDeveloperReports = !diagnostics && developerReportsAvailable();
  const canSendDeveloperReports = isConnected && connectionSecurity.mode === 'https' &&
    connectionSecurity.certificateVerified;
  const [reports, setReports] = React.useState<DiagnosticReportSummary[]>([]);
  const [diagnosticState, setDiagnosticState] = React.useState<'loading' | 'loaded' | 'failed'>('loading');
  const [selectedReports, setSelectedReports] = React.useState<ReadonlySet<string>>(new Set());
  const exportInProgress = React.useRef(false);
  const [isExporting, setIsExporting] = React.useState(false);
  const [deliveryMessage, setDeliveryMessage] = React.useState('');
  const sendableReports = reports.filter(report => report.environment === 'test' &&
    report.schemaVersion === 6 && report.completionStatus !== 'running' && report.completedAt !== undefined);
  const selectedSendablePaths = sendableReports.filter(report => selectedReports.has(report.path)).map(report => report.path);

  const loadDiagnostics = React.useCallback(async () => {
    setDiagnosticState('loading');
    try {
      const loadedReports = await (diagnostics?.listReports ?? listDiagnosticReports)();
      setReports(loadedReports);
      setSelectedReports(current => new Set(loadedReports.filter(report => current.has(report.path)).map(report => report.path)));
      setDiagnosticState('loaded');
    } catch {
      setReports([]);
      setDiagnosticState('failed');
    }
  }, [diagnostics]);

  React.useEffect(() => {
    const timeout = setTimeout(() => { void loadDiagnostics(); }, 0);
    return () => clearTimeout(timeout);
  }, [loadDiagnostics]);

  async function shareDiagnostics(share: () => Promise<boolean>) {
    if (exportInProgress.current) return;
    exportInProgress.current = true;
    setIsExporting(true);
    try {
      if (!await share()) Alert.alert('Diagnostics unavailable', 'Refresh the list and choose available reports.');
    } catch {
      Alert.alert('Could not export diagnostics', 'The diagnostic export could not be opened.');
    } finally {
      exportInProgress.current = false;
      setIsExporting(false);
    }
  }

  function toggleReportSelection(path: string) {
    setSelectedReports(current => {
      const next = new Set(current);
      if (next.has(path)) next.delete(path);
      else next.add(path);
      return next;
    });
  }

  async function sendReportsToWindows(paths: readonly string[]) {
    if (exportInProgress.current || !canSendDeveloperReports || paths.length === 0) return;
    exportInProgress.current = true;
    setIsExporting(true);
    setDeliveryMessage('Sending reports to Windows…');
    try {
      const sent = await sendDeveloperReportsToWindows(paths);
      setDeliveryMessage(sent === paths.length
        ? `${sent} of ${paths.length} reports saved in Reports on Windows.`
        : `${sent} of ${paths.length} reports confirmed by Windows. All reports are still on this iPhone.`);
    } finally {
      exportInProgress.current = false;
      setIsExporting(false);
    }
  }

  const openGithub = React.useCallback(async () => {
    if (openProjectLink) {
      openProjectLink();
      return;
    }
    try {
      if (!await Linking.canOpenURL('https://github.com/RonPiece')) throw new Error('Unavailable');
      await Linking.openURL('https://github.com/RonPiece');
    } catch {
      Alert.alert('Could not open link', 'The GitHub page could not be opened on this device.');
    }
  }, [openProjectLink]);

  const secure = isConnected && connectionSecurity.mode === 'https' && connectionSecurity.certificateVerified;
  return (
    <View className="flex-1 bg-background dark:bg-background-dark">
      <SafeAreaView edges={['top']} className="flex-1">
        <ScreenHeader title="Settings" subtitle="Transfer preferences and privacy" />
        <ScrollView contentContainerStyle={{ paddingHorizontal: 16, paddingBottom: 32 }}>
          <UiPreviewEntry />
          {expectedServerEnvironment() === 'test' && (
            <View className="items-center mb-1"><StatusBadge label="TEST ENVIRONMENT" tone="warning" icon="flask-outline" /></View>
          )}

          <SectionTitle>Appearance</SectionTitle>
          <SettingsGroup>
            <View className="px-4 pt-3">
              <Text className="text-[13px] text-on-surface-variant dark:text-on-surface-variant-dark mb-3">System follows your phone. Light and Dark override it for this app.</Text>
              <SegmentedControl label="App appearance" value={preference} onChange={setPreference}
                options={[{ value: 'system', label: 'System' }, { value: 'light', label: 'Light' }, { value: 'dark', label: 'Dark' }]} />
            </View>
          </SettingsGroup>

          <SectionTitle>Connection</SectionTitle>
          <SettingsGroup>
            <SettingRow
              title="Nearby Discovery"
              detail={nativeHttpsAvailable ? 'Find enabled receivers on this Wi-Fi network.' : 'Requires the installed app; QR and manual connection remain available.'}
              value={nearbyDiscoveryEnabled}
              onChange={onNearbyDiscoveryChange}
              disabled={!nativeHttpsAvailable}
            />
            <Divider />
            <InfoRow
              icon="desktop-outline"
              title="Current Receiver"
              detail={isConnected ? 'Connected receiver is available for transfers.' : 'No receiver is connected.'}
              badge={<StatusBadge label={isConnected ? 'Connected' : 'Offline'} tone={isConnected ? 'success' : 'neutral'} />}
            />
          </SettingsGroup>

          <SectionTitle>Transfers</SectionTitle>
          <SettingsGroup>
            <SettingRow
              title="Skip Exact Duplicates"
              detail="Recommended. Windows verifies byte-identical files with SHA-256 before skipping."
              value={skipExactDuplicates}
              onChange={onSkipExactDuplicatesChange}
            />
            <Divider />
            {Platform.OS === 'ios' && <>
              <SettingRow
                title="Include Additional Media Components"
                detail="Also transfer Live Photo motion, RAW companions, and original edited versions."
                value={includeAdditionalMediaComponents}
                onChange={onIncludeAdditionalMediaComponentsChange}
              />
              <Divider />
            </>}
            <SettingRow
              title="Transfer While Preparing"
              detail="Start sending prepared groups while remaining media is analyzed. Large selections use this automatically to protect storage."
              value={preparationMode === 'streaming'}
              onChange={enabled => onPreparationModeChange(enabled ? 'streaming' : 'prepare-first')}
            />
          </SettingsGroup>

          <SectionTitle>Security & Compatibility</SectionTitle>
          <SettingsGroup>
            <InfoRow
              icon="shield-checkmark-outline"
              title="Pinned TLS"
              detail={secure ? `${connectionSecurity.tlsVersion || 'TLS version unavailable'}; certificate verified.` : nativeHttpsAvailable ? 'Verified when securely connected.' : 'Requires the installed app.'}
              badge={<StatusBadge label={secure ? 'Verified' : 'Not verified'} tone={secure ? 'success' : 'neutral'} />}
            />
            <Divider />
            <InfoRow icon="people-outline" title="Windows Approval" detail="First trust requires explicit approval on the receiver." />
            <Divider />
            <InfoRow icon="cloud-offline-outline" title="No Cloud Required" detail="Files transfer directly to your receiver without cloud storage." />
            <Divider />
            <SettingRow
              title="Use Unencrypted HTTP"
              detail={nativeHttpsAvailable ? 'Compatibility only. HTTPS remains preferred.' : 'Expo Go uses HTTP with the compatibility uploader.'}
              value={allowInsecureHttp}
              onChange={onAllowInsecureHttpChange}
              disabled={!nativeHttpsAvailable}
              onInfo={onExplainUnencryptedHttp}
              infoLabel="Explain unencrypted HTTP"
              danger
            />
          </SettingsGroup>

          <SectionTitle>{showDeveloperReports ? 'Developer Reports' : 'Support & Diagnostics'}</SectionTitle>
          <SettingsGroup>
            <InfoRow icon="document-text-outline" title="Transfer Diagnostics" detail={showDeveloperReports
              ? `${reports.length} saved · Up to ${DEVELOPER_REPORT_LIMIT} reports, 7 days and 5 MiB. Select reports to share as JSON.`
              : 'Share an individual report or export all reports as JSON. Reports exclude file names, credentials and device location.'} />
            {showDeveloperReports && (
              <>
                <Divider />
                {onRunDeveloperFilesCheck && (
                  <View className="px-4 py-3">
                    <SecondaryButton title={isPickingDeveloperFiles ? 'Choosing files…' : 'Run Files check'} icon="play-outline" onPress={onRunDeveloperFilesCheck}
                      disabled={!canSendDeveloperReports || isPickingDeveloperFiles || isExporting} />
                    <Text className="text-[12px] leading-4 text-on-surface-variant dark:text-on-surface-variant-dark mt-2">
                      Selected files transfer immediately. The app then sends the report to this Windows TEST receiver.
                    </Text>
                  </View>
                )}
                <Divider />
                <View className="px-4 py-2 flex-row items-center">
                  <TouchableOpacity accessibilityRole="button" disabled={diagnosticState === 'loading' || isExporting} onPress={() => void loadDiagnostics()} className="flex-1 min-h-[44px] justify-center">
                    <Text className="text-primary dark:text-primary-dark font-semibold">Refresh reports</Text>
                  </TouchableOpacity>
                  <Text className="text-on-surface dark:text-on-surface-dark mr-2">{selectedReports.size} selected</Text>
                  <DiagnosticExportButton label="Share selected reports" onPress={() => void shareDiagnostics(() => exportSelectedDiagnosticReports([...selectedReports]))} disabled={isExporting || diagnosticState !== 'loaded' || selectedReports.size === 0} />
                </View>
                <View className="px-4 pb-3 gap-2">
                  <SecondaryButton title="Send selected to Windows" onPress={() => void sendReportsToWindows(selectedSendablePaths)}
                    disabled={!canSendDeveloperReports || isExporting || selectedSendablePaths.length === 0} />
                  <SecondaryButton title="Send all finished to Windows" onPress={() => void sendReportsToWindows(sendableReports.map(report => report.path))}
                    disabled={!canSendDeveloperReports || isExporting || sendableReports.length === 0} />
                  {(!canSendDeveloperReports || deliveryMessage) && (
                    <Text accessibilityLiveRegion="polite" className="text-[12px] leading-4 text-on-surface-variant dark:text-on-surface-variant-dark">
                      {canSendDeveloperReports ? deliveryMessage : 'Connect to your Windows TEST receiver to send reports.'}
                    </Text>
                  )}
                </View>
              </>
            )}
            {reports.map((report, index) => (
              <React.Fragment key={report.path}>
                <Divider />
                <View testID={`diagnostic-report-row-${index}`} className="px-4 py-3 flex-row items-center">
                  {showDeveloperReports ? (
                    <TouchableOpacity accessibilityRole="checkbox" accessibilityLabel={`Select diagnostic transfer ${index + 1}`} accessibilityState={{ checked: selectedReports.has(report.path), disabled: isExporting }}
                      disabled={isExporting} onPress={() => toggleReportSelection(report.path)} className="w-11 h-11 items-center justify-center">
                      <Ionicons name={selectedReports.has(report.path) ? 'checkbox-outline' : 'square-outline'} size={22} color={palette.primary} />
                    </TouchableOpacity>
                  ) : <Ionicons name="document-outline" size={20} color={palette.primary} />}
                  <View className="flex-1 ml-3">
                    <Text className="text-[14px] font-semibold text-on-surface dark:text-on-surface-dark">{new Date(report.startedAt).toLocaleString()}</Text>
                    <Text className="text-[12px] text-on-surface-variant dark:text-on-surface-variant-dark">
                      {report.selectedAssets.toLocaleString()} selected · {report.environment === 'test' ? 'TEST' : 'Production'}{report.developerScenario === 'ios-files' ? ' · Files check' : ''}
                    </Text>
                    <View className="self-start mt-1">
                      <StatusBadge label={diagnosticStatus[report.completionStatus].label} tone={diagnosticStatus[report.completionStatus].tone} />
                    </View>
                    {report.outcomes && (
                      <Text className="text-[12px] text-on-surface-variant dark:text-on-surface-variant-dark mt-1">
                        {report.outcomes.uploaded.toLocaleString()} uploaded · {report.outcomes.skipped.toLocaleString()} skipped · {report.outcomes.failed.toLocaleString()} failed
                      </Text>
                    )}
                  </View>
                  <DiagnosticExportButton label={`Export diagnostic transfer ${index + 1}`} onPress={() => void shareDiagnostics(() => (diagnostics?.exportReport ?? exportDiagnosticReport)(report.path))} disabled={isExporting || diagnosticState !== 'loaded'} />
                </View>
              </React.Fragment>
            ))}
            {diagnosticState === 'loading' && <Text className="px-4 pb-4 text-[13px] text-on-surface-variant dark:text-on-surface-variant-dark">Loading diagnostics…</Text>}
            {diagnosticState === 'failed' && <TouchableOpacity accessibilityRole="button" accessibilityLabel="Retry loading diagnostics" onPress={() => void loadDiagnostics()} className="px-4 py-3 min-h-[48px] justify-center"><Text className="text-error dark:text-error-dark text-[13px]">Diagnostics could not be loaded. Tap to retry.</Text></TouchableOpacity>}
            {diagnosticState === 'loaded' && reports.length === 0 && <Text className="px-4 pb-4 text-[13px] text-on-surface-variant dark:text-on-surface-variant-dark">No diagnostic reports are available.</Text>}
            <Divider />
            <View testID="diagnostic-export-all-row" className="px-4 py-3 flex-row items-center">
              <Ionicons name="documents-outline" size={21} color={palette.primary} />
              <Text className="text-on-surface dark:text-on-surface-dark font-semibold ml-3 flex-1 mr-2">Export all available reports</Text>
              <DiagnosticExportButton label="Export all transfer diagnostics" onPress={() => void shareDiagnostics(diagnostics?.exportAll ?? exportAllDiagnosticReports)} disabled={isExporting || diagnosticState !== 'loaded' || reports.length === 0} />
            </View>
          </SettingsGroup>

          <SectionTitle>About</SectionTitle>
          <SettingsGroup>
            <InfoRow icon="information-circle-outline" title="App Version" detail={`Local Media Transfer · ${MOBILE_APP_VERSION}`} />
            <Divider />
            <InfoRow icon="server-outline" title="Server Version" detail={serverVersion ?? (api.serverVersion || 'Unavailable while disconnected')} />
            <Divider />
            <TouchableOpacity accessibilityRole="link" onPress={() => void openGithub()} className="px-4 py-4 flex-row items-center">
              <Ionicons name="logo-github" size={22} color={palette.onSurface} />
              <Text className="text-[16px] text-on-surface dark:text-on-surface-dark ml-3 flex-1">Project on GitHub</Text>
              <Ionicons name="open-outline" size={18} color={palette.onSurfaceVariant} />
            </TouchableOpacity>
          </SettingsGroup>
        </ScrollView>
      </SafeAreaView>
    </View>
  );
}
