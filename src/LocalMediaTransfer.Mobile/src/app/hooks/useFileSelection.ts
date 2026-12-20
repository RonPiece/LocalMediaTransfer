import React from 'react';

import { api } from '@/api/ApiClient';
import { nativeCapabilities } from '@/services/NativeCapabilities';
import { documentSizeBlocker, type DocumentAsset } from '@/services/upload/TransferAsset';
import { TransferLimits } from '@/services/upload/transferLimits';
import type { ScreenState } from '../types';

type Review = {
  files: DocumentAsset[];
  receiver: string;
  connectionRevision: number;
};

function release(files: DocumentAsset[]) {
  if (files.length) void nativeCapabilities.clearDocuments(files.map(file => file.id)).catch(() => undefined);
}

export function useFileSelection({
  screen, receiverName, canSend, onReview, onHome, onSend, onError,
}: {
  screen: ScreenState;
  receiverName?: string;
  canSend: boolean;
  onReview: () => void;
  onHome: () => void;
  onSend: (files: DocumentAsset[], developerCheckRevision?: number) => void;
  onError: (title: string, message: string) => void;
}) {
  const [review, setReview] = React.useState<Review | null>(null);
  const [isPicking, setIsPicking] = React.useState(false);
  // Retain security-scoped URL handles until the review or results flow ends.
  // Temporary copies belong to the upload manager and are released separately.
  const selection = React.useRef<Review | null>(null);
  const sending = React.useRef(false);
  const picking = React.useRef(false);
  const current = React.useRef({ screen, canSend });
  React.useLayoutEffect(() => {
    current.current = { screen, canSend };
  }, [screen, canSend]);

  const discard = React.useCallback(() => {
    if (selection.current) release(selection.current.files);
    selection.current = null;
    sending.current = false;
    setReview(null);
  }, []);

  React.useEffect(() => {
    if (screen !== 'file-review' && screen !== 'transfer' && selection.current) discard();
  }, [screen, discard]);

  React.useEffect(() => () => {
    current.current = { screen: 'connect', canSend: false };
    if (selection.current) release(selection.current.files);
  }, []);

  const receiverChanged = () => {
    discard();
    onHome();
    onError('Receiver changed', 'Choose your files again for this receiver.');
  };

  const open = async (developerCheck = false) => {
    const from = current.current.screen;
    const previous = from === 'file-review' ? selection.current : null;
    if ((developerCheck ? from !== 'settings' : from !== 'home' && from !== 'file-review') ||
      picking.current || !nativeCapabilities.filesAvailable) return;
    // Once a review exists, users can edit it even during a temporary outage.
    if (!previous && !current.current.canSend) return;
    const connectionRevision = api.connectionRevision;
    if (previous && previous.connectionRevision !== connectionRevision) {
      receiverChanged();
      return;
    }
    picking.current = true;
    setIsPicking(true);
    try {
      const receiver = previous?.receiver || receiverName || new URL(api.url).host || 'Connected receiver';
      const retainedIds = previous?.files.map(file => file.id) ?? [];
      const result = await nativeCapabilities.pickDocuments(retainedIds);
      if (current.current.screen !== from || connectionRevision !== api.connectionRevision) {
        release(result.items);
        return;
      }
      const currentFiles = previous ? selection.current?.files ?? [] : [];
      if (result.status === 'too-many' || currentFiles.length + result.items.length > TransferLimits.MaxQueuedFiles) {
        release(result.items);
        onError('Too many files', `Choose up to ${TransferLimits.MaxQueuedFiles.toLocaleString()} files at a time. Your current selection was kept.`);
        return;
      }
      if (!result.items.length) return;
      if (developerCheck && (!current.current.canSend || result.items.some(file => documentSizeBlocker(file.size)))) {
        release(result.items);
        onError('Could not start Files check', 'Use a connected TEST receiver and choose non-empty files within the size limit.');
        return;
      }
      const next = { files: [...currentFiles, ...result.items], receiver, connectionRevision };
      selection.current = next;
      setReview(next);
      if (developerCheck) {
        sending.current = true;
        onSend(next.files, connectionRevision);
      } else if (!previous) {
        onReview();
      }
    } catch {
      if (current.current.screen === from) onError('Could not open Files', 'Try opening the file picker again.');
    } finally {
      picking.current = false;
      setIsPicking(false);
    }
  };

  const changeFiles = (files: DocumentAsset[]) => {
    if (!selection.current) return;
    const next = { ...selection.current, files };
    selection.current = next;
    setReview(next);
  };

  const remove = (id: string) => {
    if (!selection.current || picking.current || sending.current) return;
    release(selection.current.files.filter(file => file.id === id));
    changeFiles(selection.current.files.filter(file => file.id !== id));
  };

  const recordSize = React.useCallback((id: string, size: number) => {
    const chosen = selection.current;
    const file = chosen?.files.find(item => item.id === id);
    if (!chosen || !file || sending.current || file.size === size) return;
    const next = { ...chosen, files: chosen.files.map(file => file.id === id ? { ...file, size } : file) };
    selection.current = next;
    setReview(next);
  }, []);

  const send = () => {
    const chosen = selection.current;
    if (picking.current || sending.current || !chosen?.files.length) return;
    if (chosen.connectionRevision !== api.connectionRevision) {
      receiverChanged();
      return;
    }
    if (!current.current.canSend || chosen.files.some(file => documentSizeBlocker(file.size))) return;
    sending.current = true;
    onSend(chosen.files);
  };

  const retryFailed = (ids: string[]) => {
    const chosen = selection.current;
    if (current.current.screen !== 'transfer' || !chosen || !sending.current) return;
    if (chosen.connectionRevision !== api.connectionRevision) {
      receiverChanged();
      return;
    }
    const retryIds = new Set(ids);
    const retryFiles = chosen.files.filter(file => retryIds.has(file.id));
    if (!retryFiles.length) return;
    release(chosen.files.filter(file => !retryIds.has(file.id)));
    sending.current = false;
    changeFiles(retryFiles.map(file => ({ ...file, verifyPreviousVersion: true })));
    onReview();
  };

  return {
    review, isPicking, open, remove, recordSize, send, retryFailed,
    cancel: () => { if (!picking.current) { discard(); onHome(); } },
  };
}
