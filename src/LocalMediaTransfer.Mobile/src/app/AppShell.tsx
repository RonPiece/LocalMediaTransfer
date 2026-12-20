import React from 'react';
import { Platform, Text, View } from 'react-native';
import AsyncStorage from '@react-native-async-storage/async-storage';
import * as SecureStore from 'expo-secure-store';

import { api } from '@/api/ApiClient';
import { connectionStorageKeys, receiverCredentialKey } from '@/config/storageKeys';
import type { TransferAsset } from '@/services/upload/TransferAsset';
import { nativeCapabilities } from '@/services/NativeCapabilities';
import { mobileClientEnvironment } from '@/config/runtimeEnvironment';
import AppNavigator from './AppNavigator';
import { useFileSelection } from './hooks/useFileSelection';
import { useAlertGate } from './hooks/useAlertGate';
import { useConnectionController } from './hooks/useConnectionController';
import { useConnectionHealth } from './hooks/useConnectionHealth';
import { useConnectionPreferences } from './hooks/useConnectionPreferences';
import { useDiscoveryController } from './hooks/useDiscoveryController';
import { parseSavedConnection, usePairingController } from './hooks/usePairingController';
import { useTrustedConnection } from './hooks/useTrustedConnection';
import { useTransferPreferences } from './hooks/useTransferPreferences';
import { SavedConnection, ScreenState } from './types';
import { PreparationMode } from '@/services/upload/types';
import { useReceiverHistory } from '@/features/history/useReceiverHistory';
import { pruneProblemPreviews } from '@/services/history/ProblemPreviewStore';
import { PreviewWorkspace } from '@lmt/ui-preview';
import { createActiveConnection } from '@/features/connection/connectionPresentation';
import { developerReportsAvailable } from '@/services/diagnostics/DiagnosticStorage';

export default function AppShell() {
  const requestedEnvironment = mobileClientEnvironment(nativeCapabilities.available);
  const installedEnvironment = nativeCapabilities.getInstalledEnvironment();
  if (installedEnvironment !== requestedEnvironment) {
    return <View accessibilityRole="alert" style={{ flex: 1, justifyContent: 'center', padding: 24, backgroundColor: '#FFF7F6' }}>
      <Text style={{ color: '#9B2119', fontSize: 20, fontWeight: '600' }}>App environment mismatch</Text>
      <Text style={{ color: '#3B2725', marginTop: 12 }}>
        This installed app is {installedEnvironment ?? 'unrecognized'}, but its JavaScript requests {requestedEnvironment}.
        Install the matching app build.
      </Text>
    </View>;
  }
  if (requestedEnvironment === 'test') {
    return <PreviewWorkspace><MatchedAppShell /></PreviewWorkspace>;
  }
  return <MatchedAppShell />;
}

function MatchedAppShell() {
  React.useEffect(() => { void pruneProblemPreviews().catch(() => undefined); }, []);
  const [appState, setAppState] = React.useState<ScreenState>('connect');
  const [selectedAssets, setSelectedAssets] = React.useState<TransferAsset[]>([]);
  const [qrScanRequestId, setQrScanRequestId] = React.useState(0);
  const [activeTransferPreferences, setActiveTransferPreferences] = React.useState<{
    preparationMode: PreparationMode;
    skipExactDuplicates: boolean;
    includeAdditionalMediaComponents: boolean;
    developerCheckRevision?: number;
  }>({
    preparationMode: 'prepare-first',
    skipExactDuplicates: true,
    includeAdditionalMediaComponents: false,
  });
  const connectionAttemptRef = React.useRef(false);
  const [savedReceiver, setSavedReceiver] = React.useState<SavedConnection | null>(null);

  const {
    isServerConnected,
    setIsServerConnected,
    pairingDesktopName,
    setPairingDesktopName,
    connectionSecurity,
    setConnectionSecurity,
    isConnecting,
    setIsConnecting,
    markDisconnected,
    markHttpConnected,
    markSecureConnected,
  } = useConnectionController();

  const nativeHttpsAvailable = nativeCapabilities.capabilities?.pinnedHttps ?? nativeCapabilities.available;
  const { showAlertOnce, confirmOnce } = useAlertGate();
  const reportPreferencePersistenceError = React.useCallback(() => {
    showAlertOnce(
      'Setting not saved',
      'The choice is active for this session, but it could not be saved for the next time you open the app.',
    );
  }, [showAlertOnce]);
  const {
    nearbyDiscoveryEnabled,
    setNearbyDiscoveryEnabled,
    allowInsecureHttp,
    persistNearbyDiscovery,
    persistAllowInsecureHttp,
  } = useConnectionPreferences({ onPersistenceError: reportPreferencePersistenceError });
  const effectiveAllowInsecureHttp = allowInsecureHttp || !nativeHttpsAvailable;
  const {
    preparationMode,
    persistPreparationMode,
    skipExactDuplicates,
    persistSkipExactDuplicates,
    includeAdditionalMediaComponents,
    persistIncludeAdditionalMediaComponents,
  } = useTransferPreferences({ onPersistenceError: reportPreferencePersistenceError });
  const {
    discoveredServers,
    isDiscovering,
    discoveryFailed,
    performDiscovery,
    discoverServers,
    clearDiscoveredServers,
  } = useDiscoveryController({ enabled: nearbyDiscoveryEnabled });

  const requestQrScan = React.useCallback(() => {
    setAppState('connect');
    setTimeout(() => setQrScanRequestId(value => value + 1), 0);
  }, []);
  const resetConnectionAttempt = React.useCallback(() => {
    connectionAttemptRef.current = false;
    setIsConnecting(false);
    setPairingDesktopName(null);
  }, [setIsConnecting, setPairingDesktopName]);
  const { getDeviceIdentity, connectTrusted } = useTrustedConnection({
    setAppState,
    setConnectionSecurity,
    setIsServerConnected,
    setIsConnecting,
    setPairingDesktopName,
    showAlertOnce,
    requestQrScan,
    resetConnectionAttempt,
  });

  const {
    handleConnect,
    handleDiscoveredServer,
    updateAllowInsecureHttp,
    explainUnencryptedHttp,
    explainNearbyDiscovery,
    resetHttpSessionApproval,
  } = usePairingController({
    nativeHttpsAvailable,
    effectiveAllowInsecureHttp,
    connectionSecurity,
    setAppState,
    setIsConnecting,
    setPairingDesktopName,
    markDisconnected,
    markHttpConnected,
    markSecureConnected,
    getDeviceIdentity,
    connectTrusted,
    showAlertOnce,
    confirmOnce,
    requestQrScan,
    persistAllowInsecureHttp,
    connectionAttemptRef,
  });

  React.useEffect(() => {
    if (appState === 'connect' && nearbyDiscoveryEnabled) performDiscovery();
  }, [appState, nearbyDiscoveryEnabled, performDiscovery]);

  React.useEffect(() => {
    api.setAuthenticationFailureHandler(reason => {
      api.setConfig('', '');
      nativeCapabilities.clearSecureConnection();
      markDisconnected();
      AsyncStorage.removeItem(connectionStorageKeys.lastServer()).catch(() => undefined);
      setQrScanRequestId(0);
      setAppState('connect');
      if (reason === 'receiver-trust-failed') {
        showAlertOnce('Secure receiver could not be verified', 'Scan the current QR code on the intended Windows receiver before sending again.');
      }
    });
    return () => api.setAuthenticationFailureHandler(null);
  }, [markDisconnected, showAlertOnce]);

  const { status: connectionHealthStatus, retryConnection } = useConnectionHealth({
    appState,
    setIsServerConnected,
  });
  const {
    items: historyItems,
    loading: historyLoading,
    error: historyError,
    refresh: refreshHistory,
    confirmClear: confirmClearHistory,
  } = useReceiverHistory({ isConnected: isServerConnected });

  React.useEffect(() => {
    if (appState !== 'home' && appState !== 'connect') return;
    let active = true;
    AsyncStorage.getItem(connectionStorageKeys.lastServer())
      .catch(() => null)
      .then(value => {
        if (active) setSavedReceiver(parseSavedConnection(value));
      });
    return () => { active = false; };
  }, [appState]);

  React.useEffect(() => {
    if (isServerConnected && (appState === 'home' || appState === 'history')) {
      void refreshHistory();
    }
  }, [appState, isServerConnected, refreshHistory]);

  const handleTrustedReconnect = React.useCallback(async () => {
    if (!savedReceiver || connectionAttemptRef.current) return;
    const credential = await SecureStore.getItemAsync(await receiverCredentialKey(savedReceiver)).catch(() => null);
    if (!credential) {
      showAlertOnce('Pairing required', 'The approved-device credential is missing. Scan the Windows QR code again.');
      return;
    }
    connectionAttemptRef.current = true;
    setIsConnecting(true);
    try {
      await connectTrusted(savedReceiver, credential, false);
    } finally {
      connectionAttemptRef.current = false;
      setIsConnecting(false);
    }
  }, [connectTrusted, savedReceiver, setIsConnecting, showAlertOnce]);

  const handleTransfer = React.useCallback((assets: TransferAsset[], developerCheckRevision?: number) => {
    const includeComponents = Platform.OS === 'ios' && assets[0]?.type !== 'file' && includeAdditionalMediaComponents;
    setActiveTransferPreferences({
      preparationMode,
      skipExactDuplicates,
      includeAdditionalMediaComponents: includeComponents,
      developerCheckRevision,
    });
    const selectionSessionId = `selection-${Date.now()}`;
    setSelectedAssets(assets.map(asset => ({ ...asset, selectionSessionId })));
    setAppState('transfer');
  }, [includeAdditionalMediaComponents, preparationMode, skipExactDuplicates]);

  const filesConnected = isServerConnected &&
    connectionSecurity.mode === 'https' && connectionSecurity.certificateVerified;
  const fileSelection = useFileSelection({
    screen: appState,
    receiverName: savedReceiver?.httpsUrl === api.url ? savedReceiver?.name : undefined,
    canSend: filesConnected,
    onReview: () => setAppState('file-review'),
    onHome: () => setAppState('home'),
    onSend: handleTransfer,
    onError: showAlertOnce,
  });

  const updateNearbyDiscovery = React.useCallback((enabled: boolean) => {
    if (!enabled) {
      setNearbyDiscoveryEnabled(false);
      clearDiscoveredServers();
      persistNearbyDiscovery(false);
      return;
    }
    showAlertOnce(
      'Enable nearby discovery?',
      'Enable Nearby Desktop Discovery in both places: here on your phone and in Local Media Transfer > Settings on Windows. The app sends credential-free UDP requests on this Wi-Fi network; QR pairing and Windows approval are still required for first trust.',
      [
        { text: 'Keep disabled', style: 'cancel' },
        { text: 'Enable discovery', onPress: () => persistNearbyDiscovery(true) },
      ],
    );
  }, [clearDiscoveredServers, persistNearbyDiscovery, setNearbyDiscoveryEnabled, showAlertOnce]);

  const handleDisconnect = React.useCallback(async () => {
    api.setConfig('', '');
    nativeCapabilities.clearSecureConnection();
    resetHttpSessionApproval();
    markDisconnected();
    setQrScanRequestId(0);
    setAppState('connect');
  }, [markDisconnected, resetHttpSessionApproval]);

  return (
    <AppNavigator
      navigation={{
        appState: appState,
        selectedAssets: selectedAssets,
        scanRequestId: qrScanRequestId,
        onOpenPicker: () => setAppState('picker'),
        files: {
          available: nativeCapabilities.filesAvailable,
          connected: filesConnected,
          review: fileSelection.review,
          isPicking: fileSelection.isPicking,
          onSize: fileSelection.recordSize,
          onRetryFailed: fileSelection.retryFailed,
          onOpen: () => void fileSelection.open(),
          onRemove: fileSelection.remove,
          onCancel: fileSelection.cancel,
          onSend: fileSelection.send,
        },
        onTransfer: handleTransfer,
        developerCheckRevision: activeTransferPreferences.developerCheckRevision,
        onRunDeveloperFilesCheck: developerReportsAvailable() && nativeCapabilities.filesAvailable
          ? () => void fileSelection.open(true)
          : undefined,
        onCancelPicker: () => setAppState('home'),
        onCancelTransfer: () => {
          setSelectedAssets([]);
          setAppState('home');
        },
        onCompleteTransfer: () => {
          setSelectedAssets([]);
          setAppState('home');
          void refreshHistory();
        },
        onSelectTab: setAppState,
      }}
      connection={{
        activeConnection: createActiveConnection({ address: api.url, isConnected: isServerConnected,
          savedReceiver, discoveredServers, security: connectionSecurity, healthStatus: connectionHealthStatus }),
        isServerConnected: isServerConnected,
        isConnecting: isConnecting,
        pairingDesktopName: pairingDesktopName,
        connectionSecurity: connectionSecurity,
        connectionHealthStatus: connectionHealthStatus,
        onConnect: handleConnect,
        onConnectDiscovered: handleDiscoveredServer,
        onDisconnect: handleDisconnect,
        onRetryConnection: retryConnection,
        savedReceiver,
        onConnectTrusted: handleTrustedReconnect,
      }}
      preferences={{
        nearbyDiscoveryEnabled: nearbyDiscoveryEnabled,
        allowInsecureHttp: effectiveAllowInsecureHttp,
        nativeHttpsAvailable: nativeHttpsAvailable,
        preparationMode: appState === 'transfer'
        ? activeTransferPreferences.preparationMode
        : preparationMode,
        skipExactDuplicates: appState === 'transfer'
        ? activeTransferPreferences.skipExactDuplicates
        : skipExactDuplicates,
        includeAdditionalMediaComponents: appState === 'transfer'
        ? activeTransferPreferences.includeAdditionalMediaComponents
        : includeAdditionalMediaComponents,
        onAllowInsecureHttpChange: updateAllowInsecureHttp,
        onExplainUnencryptedHttp: explainUnencryptedHttp,
        onExplainNearbyDiscovery: explainNearbyDiscovery,
        onNearbyDiscoveryChange: updateNearbyDiscovery,
        onPreparationModeChange: persistPreparationMode,
        onSkipExactDuplicatesChange: persistSkipExactDuplicates,
        onIncludeAdditionalMediaComponentsChange: persistIncludeAdditionalMediaComponents,
      }}
      discovery={{
        discoveredServers: discoveredServers,
        isDiscovering: isDiscovering,
        discoveryFailed: discoveryFailed,
        onEnableNearbyDiscovery: () => updateNearbyDiscovery(true),
        onRefreshDiscovery: discoverServers,
      }}
      history={{
        items: historyItems,
        loading: historyLoading,
        error: historyError,
        onRefresh: refreshHistory,
        onClear: confirmClearHistory,
      }}
    />
  );
}
