import type { MediaAsset } from '../MediaScanner';

export type DocumentAsset = {
  type: 'file';
  id: string;
  filename: string;
  size?: number;
};

export type TransferAsset = MediaAsset | DocumentAsset;
