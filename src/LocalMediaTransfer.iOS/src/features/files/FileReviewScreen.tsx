import React from 'react';
import { FlatList, Pressable, Text, View } from 'react-native';
import { SafeAreaView } from 'react-native-safe-area-context';
import { Ionicons } from '@expo/vector-icons';

import { PrimaryButton, ScreenHeader } from '@/components/ui';
import { formatBytes } from '@/features/transfer/transferPresentation';
import { nativeCapabilities } from '@/services/NativeCapabilities';
import { documentSizeBlocker, type DocumentAsset } from '@/services/upload/TransferAsset';
import { useThemePalette } from '@/theme';

type Props = {
  files: DocumentAsset[];
  receiver: string;
  connected: boolean;
  isPicking: boolean;
  onAdd: () => void;
  onSize: (id: string, size: number) => void;
  onRemove: (id: string) => void;
  onRetry: () => void;
  onCancel: () => void;
  onSend: () => void;
};

function FileReviewRow({ item, onRemove, onSize, disabled }: {
  item: DocumentAsset;
  onRemove: Props['onRemove'];
  onSize: Props['onSize'];
  disabled: boolean;
}) {
  const palette = useThemePalette();
  const { size } = item;
  const blocker = documentSizeBlocker(size);
  React.useEffect(() => {
    if (item.size !== undefined) return;
    let active = true;
    void nativeCapabilities.documentSize(item.id).then(value => {
      if (active && value !== undefined) onSize(item.id, value);
    }).catch(() => undefined);
    return () => { active = false; };
  }, [item.id, item.size, onSize]);

  return (
    <View className="flex-row items-center border-b border-separator dark:border-separator-dark py-2">
      <Ionicons name="document-outline" size={24} color={palette.primary} />
      <View className="flex-1 min-w-0 ml-3">
        <Text className="text-[16px] text-on-surface dark:text-on-surface-dark">{item.filename}</Text>
        {size !== undefined && (
          <Text className="text-on-surface-variant dark:text-on-surface-variant-dark">{formatBytes(size)}</Text>
        )}
        {blocker && (
          <Text className="text-error dark:text-error-dark mt-1">
            {blocker === 'file-empty' ? 'Empty file' : 'File exceeds the size limit'}
          </Text>
        )}
      </View>
      <Pressable
        accessibilityRole="button"
        accessibilityLabel={`Remove ${item.filename}`}
        disabled={disabled}
        className="min-w-[44px] min-h-[44px] items-center justify-center"
        onPress={() => onRemove(item.id)}
      >
        <Ionicons name="close-circle-outline" size={22} color={palette.onSurfaceVariant} />
      </Pressable>
    </View>
  );
}

export default function FileReviewScreen({
  files, receiver, connected, isPicking, onAdd, onSize, onRemove, onRetry, onCancel, onSend,
}: Props) {
  const hasBlockedFiles = files.some(file => documentSizeBlocker(file.size));
  return (
    <SafeAreaView className="flex-1 bg-background dark:bg-background-dark">
      <ScreenHeader title="Review files" subtitle={`To ${receiver}`} icon="folder-outline" />
      <FlatList
        data={files}
        keyExtractor={item => item.id}
        contentContainerStyle={{ paddingHorizontal: 20 }}
        ListEmptyComponent={
          <Text className="py-6 text-on-surface-variant dark:text-on-surface-variant-dark">
            No files selected.
          </Text>
        }
        renderItem={({ item }) => <FileReviewRow item={item} onRemove={onRemove} onSize={onSize} disabled={isPicking} />}
      />
      <View className="px-5 pt-3">
        {!connected && (
          <Pressable accessibilityRole="button" onPress={onRetry} className="py-3">
            <Text accessibilityLiveRegion="polite" className="text-primary dark:text-primary-dark">
              Receiver disconnected. Tap to check the connection again.
            </Text>
          </Pressable>
        )}
        {hasBlockedFiles && (
          <Text className="mb-2 text-error dark:text-error-dark">
            Remove files with errors before sending.
          </Text>
        )}
        <Pressable
          accessibilityRole="button"
          disabled={isPicking}
          onPress={onAdd}
          className="min-h-[44px] items-center justify-center mb-2"
        >
          <Text className="text-primary dark:text-primary-dark font-semibold">
            {isPicking ? 'Opening Files…' : files.length ? 'Add more files' : 'Choose files'}
          </Text>
        </Pressable>
        <PrimaryButton
          title={files.length ? `Send ${files.length} ${files.length === 1 ? 'file' : 'files'}` : 'Send'}
          icon="arrow-up-outline"
          disabled={!connected || files.length === 0 || isPicking || hasBlockedFiles}
          onPress={onSend}
        />
        <Pressable accessibilityRole="button" onPress={onCancel} disabled={isPicking} className="min-h-[44px] items-center justify-center mt-2">
          <Text className="text-primary dark:text-primary-dark font-semibold">Cancel</Text>
        </Pressable>
      </View>
    </SafeAreaView>
  );
}
