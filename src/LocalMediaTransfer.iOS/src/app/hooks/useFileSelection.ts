import React from 'react';

import { api } from '@/api/ApiClient';
import { nativeCapabilities } from '@/services/NativeCapabilities';
import type { DocumentAsset } from '@/services/upload/TransferAsset';
import { TransferLimits } from '@/services/upload/transferLimits';
import type { ScreenState } from '../types';

type Review = {
  files: DocumentAsset[];
  receiver: string;
  connectionRevision: number;
};

function release(files: DocumentAsset[]) {
  void nativeCapabilities.clearDocuments(files.map(file => file.id)).catch(() => undefined);
}

export function useFileSelection({
  screen, receiverName, canSend, onReview, onHome, onSend, onError,
}: {
  screen: ScreenState;
  receiverName?: string;
  canSend: boolean;
  onReview: () => void;
  onHome: () => void;
  onSend: (files: DocumentAsset[]) => void;
  onError: (title: string, message: string) => void;
}) {
  const [review, setReview] = React.useState<Review | null>(null);
  const selection = React.useRef<Review | null>(null);
  const picking = React.useRef(false);
  const current = React.useRef({ screen, canSend });
  React.useLayoutEffect(() => {
    current.current = { screen, canSend };
  }, [screen, canSend]);

  const discard = React.useCallback(() => {
    if (selection.current) release(selection.current.files);
    selection.current = null;
    setReview(null);
  }, []);

  React.useEffect(() => {
    if (screen === 'file-review') return;
    if (!selection.current) return;
    // The app can navigate away on authentication failure as well as on Cancel.
    discard();
  }, [screen, discard]);

  React.useEffect(() => () => {
    current.current = { screen: 'connect', canSend: false };
    if (selection.current) release(selection.current.files);
  }, []);

  const open = async () => {
    if (!canSend || picking.current || !nativeCapabilities.filesAvailable) return;
    const connectionRevision = api.connectionRevision;
    picking.current = true;
    try {
      const receiver = receiverName || new URL(api.url).host || 'Connected receiver';
      const result = await nativeCapabilities.pickDocuments();
      if (current.current.screen !== 'home' || connectionRevision !== api.connectionRevision) {
        release(result.items);
        return;
      }
      if (result.status === 'too-many' || result.items.length > TransferLimits.MaxQueuedFiles) {
        release(result.items);
        onError('Too many files', `Choose up to ${TransferLimits.MaxQueuedFiles.toLocaleString()} files at a time.`);
        return;
      }
      if (!result.items.length) return;
      const next = { files: result.items, receiver, connectionRevision };
      selection.current = next;
      setReview(next);
      onReview();
    } catch {
      if (current.current.screen === 'home') onError('Could not open Files', 'Try opening the file picker again.');
    } finally {
      picking.current = false;
    }
  };

  const remove = (id: string) => {
    if (!selection.current) return;
    release(selection.current.files.filter(file => file.id === id));
    const next = { ...selection.current, files: selection.current.files.filter(file => file.id !== id) };
    selection.current = next;
    setReview(next);
  };

  const send = () => {
    const chosen = selection.current;
    if (!chosen?.files.length) return;
    if (chosen.connectionRevision !== api.connectionRevision) {
      discard();
      onHome();
      onError('Receiver changed', 'Choose your files again for this receiver.');
      return;
    }
    if (!current.current.canSend) return;
    selection.current = null; // The transfer now owns the selected handles.
    setReview(null);
    onSend(chosen.files);
  };

  return {
    review,
    open,
    remove,
    send,
    cancel: () => { discard(); onHome(); },
  };
}
