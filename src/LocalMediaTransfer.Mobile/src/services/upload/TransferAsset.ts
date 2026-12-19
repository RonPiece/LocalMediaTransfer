import type { SelectedMedia } from '../media/SelectedMedia';
import { TransferLimits } from './transferLimits';

export type DocumentAsset = {
  type: 'file';
  id: string;
  filename: string;
  size?: number;
  verifyPreviousVersion?: boolean;
};

export type TransferAsset = SelectedMedia | DocumentAsset;

export const MAX_DOCUMENT_BYTES = Math.min(
  TransferLimits.MaxFileBytes,
  TransferLimits.MaxChunksPerFile * TransferLimits.NativeChunkBytes,
);

export function documentSizeBlocker(size?: number): 'file-empty' | 'document-too-large' | undefined {
  if (size === 0) return 'file-empty';
  if (size !== undefined && size > MAX_DOCUMENT_BYTES) return 'document-too-large';
  return undefined;
}
