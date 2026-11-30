export type TransferStage =
  | 'rendition'
  | 'metadata'
  | 'filename'
  | 'preflight'
  | 'upload'
  | 'network'
  | 'server';

export const nativeUploadFailureStages = {
  unauthorized: 'network',
  'receiver-unreachable': 'network',
  'request-timeout': 'network',
  'receiver-trust-failed': 'network',
  'invalid-receiver-response': 'server',
  'receiver-start-failed': 'server',
  'receiver-save-failed': 'server',
  'receiver-storage-unavailable': 'server',
  'receiver-unavailable': 'server',
  'receiver-limit': 'server',
  'filename-conflict': 'server',
  'server-rejected': 'server',
  'file-read-failed': 'upload',
  'upload-failed': 'upload',
} as const satisfies Record<string, TransferStage>;

export type NativeUploadFailureCode = keyof typeof nativeUploadFailureStages;

export function isNativeUploadFailureCode(code: unknown): code is NativeUploadFailureCode {
  return typeof code === 'string' && Object.prototype.hasOwnProperty.call(nativeUploadFailureStages, code);
}

export type TransferErrorCode =
  | NativeUploadFailureCode
  | 'asset-info-unavailable'
  | 'file-missing'
  | 'file-size-unavailable'
  | 'temporary-storage-limit'
  | 'invalid-prepared-file'
  | 'icloud-resource-unavailable'
  | 'prepared-file-not-owned'
  | 'file-changed'
  | 'native-hashing-unavailable'
  | 'asset-not-found'
  | 'resource-not-found'
  | 'invalid-filename-request'
  | 'filename-resolution-failed'
  | 'preflight-unavailable'
  | 'file-empty'
  | 'document-unavailable'
  | 'document-not-file'
  | 'document-too-large'
  | 'document-storage-limit'
  | 'document-provider-timeout'
  | 'document-provider-busy'
  | 'document-version-changed'
  | 'document-reselect-required'
  | 'cancelled'
  | 'unexpected';

const userMessages: Record<TransferErrorCode, string> = {
  'asset-info-unavailable': 'The selected item could not be loaded from Photos.',
  'file-missing': 'The selected item is not currently available on this iPhone.',
  'file-size-unavailable': 'The selected item size could not be read.',
  'temporary-storage-limit': 'This iPhone does not have enough free space to prepare this media item. Free storage, then retry. For smaller selections, Settings > Transfer while preparing reduces temporary storage use.',
  'invalid-prepared-file': 'The prepared media item could not be registered safely. Try selecting it again.',
  'icloud-resource-unavailable': 'The original is stored in iCloud. Download it in Photos, then retry the transfer.',
  'prepared-file-not-owned': 'The prepared file is no longer part of this transfer. Prepare the selection again.',
  'file-changed': 'The prepared file changed while duplicates were being checked. Prepare it again.',
  'native-hashing-unavailable': 'Native duplicate checking is unavailable in this installed app. Reinstall or update the app before retrying.',
  'asset-not-found': 'Photos could not find the selected item.',
  'resource-not-found': 'Photos did not provide the original filename for this item.',
  'invalid-filename-request': 'The selected item had invalid filename information.',
  'filename-resolution-failed': 'The original filename could not be verified.',
  'preflight-unavailable': 'The desktop duplicate check was unavailable.',
  'document-unavailable': 'This file could not be read. Check access in Files or download it from its provider, then select it again.',
  'document-not-file': 'Select an individual file instead of a folder.',
  'document-too-large': 'This file exceeds the transfer size limit.',
  'document-provider-timeout': 'The file provider stopped responding. Open or download the file in Files, then select it again.',
  'document-provider-busy': 'File providers are still finishing earlier requests. Try again after they respond.',
  'document-version-changed': 'This file changed since the previous attempt. Choose it again in Files to send the current version.',
  'document-reselect-required': 'The previous attempt did not establish which version of this file to send. Choose it again in Files.',
  'document-storage-limit': 'There is not enough temporary space to prepare this file. Free some space and try again.',
  'file-empty': 'The selected item contains no transferable data.',
  'file-read-failed': 'The selected item could not be read.',
  'request-timeout': 'The receiver did not respond in time. Check that the receiver is awake and on the same Wi-Fi, then try again.',
  'receiver-unreachable': 'The receiver could not be reached. Check that both devices are on the same Wi-Fi, then try again.',
  'receiver-trust-failed': 'The secure receiver could not be verified. Reconnect to the receiver before sending again.',
  'invalid-receiver-response': 'The receiver returned an unexpected response. Check that Local Media Transfer is running on Windows.',
  'receiver-start-failed': 'The receiver could not start this file. Check the upload folder, free space and file size, then try again.',
  'receiver-save-failed': 'Windows could not save this file. Check free space and write access to the upload folder, then try again.',
  'receiver-storage-unavailable': 'The receiver reported insufficient storage. Free space on Windows before trying again.',
  'receiver-unavailable': 'The Windows receiver is temporarily unavailable. Check it before trying again.',
  'receiver-limit': 'The receiver rejected the file size. Check its size limit before trying again.',
  'filename-conflict': 'A different file already uses this name on Windows. Rename the file or move the existing one before trying again.',
  unauthorized: 'The desktop session changed. Scan the current QR code to reconnect.',
  'server-rejected': 'The receiver rejected this file. Check the Windows app for details before trying again.',
  'upload-failed': 'The file could not be uploaded.',
  cancelled: 'The transfer was cancelled.',
  unexpected: 'An unexpected transfer error occurred.',
};

export class TransferFailure extends Error {
  constructor(
    public readonly stage: TransferStage,
    public readonly code: TransferErrorCode,
    public readonly fatal = false,
  ) {
    super(userMessages[code]);
    this.name = 'TransferFailure';
  }
}

export function transferFailure(
  value: unknown,
  stage: TransferStage,
  fallbackCode: TransferErrorCode,
): TransferFailure {
  if (value instanceof TransferFailure) return value;
  return new TransferFailure(stage, fallbackCode);
}

export function transferErrorMessage(code: TransferErrorCode): string {
  return userMessages[code];
}
