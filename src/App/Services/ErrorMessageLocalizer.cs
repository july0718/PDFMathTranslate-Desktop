using PDFMathTranslate.Core.Domain;

namespace PDFMathTranslate.App.Services;

/// <summary>
/// Maps structured ErrorCode values to concise, user-friendly Korean summaries so raw engine
/// stack traces or argparse usage dumps are never plastered directly onto list rows.
/// Full redacted details are shown only inside collapsible "상세 보기" sections.
/// </summary>
public static class ErrorMessageLocalizer
{
    public static string? FormatSummary(TranslationError? error)
    {
        if (error is null) return null;

        return error.Code switch
        {
            ErrorCode.AuthFailed => "인증 실패: API 키 또는 권한을 확인하세요.",
            ErrorCode.RateLimited => "요청 한도 초과(429): 잠시 후 다시 시도하거나 요청 제한(QPS)을 낮추세요.",
            ErrorCode.NetworkError => "네트워크 연결 오류: 인터넷/프록시 및 서비스 주소를 확인하세요.",
            ErrorCode.InvalidProviderField => "번역 서비스 설정에 허용되지 않은 필드가 포함되어 있습니다.",
            ErrorCode.ProviderInvalid => "번역 서비스 프로필 설정이 올바르지 않습니다.",
            ErrorCode.ArgInvalid => "번역 실행 인자가 올바르지 않습니다.",
            ErrorCode.OptionsInvalid => "번역 옵션이 올바르지 않습니다.",
            ErrorCode.InputNotFound => "입력 파일 또는 첨부된 용어집 파일을 찾을 수 없습니다.",
            ErrorCode.InputNotPdf => "지원하지 않는 파일 형식입니다 (PDF만 가능).",
            ErrorCode.InputCorrupt => "손상된 PDF 파일이어서 열 수 없습니다.",
            ErrorCode.InputEncrypted => "암호로 보호된 PDF 파일입니다.",
            ErrorCode.OutputNotProduced => "번역 결과 PDF가 생성되지 않았습니다.",
            ErrorCode.OutputMoveFailed => "번역 결과를 저장 폴더로 옮기지 못했습니다.",
            ErrorCode.DiskFull => "디스크 공간이 부족합니다.",
            ErrorCode.EngineNotInstalled => "번역 엔진이 설치되어 있지 않습니다.",
            ErrorCode.EngineIncompatible => "현재 엔진 버전과 브리지가 호환되지 않습니다.",
            ErrorCode.BridgeStartFailed => "번역 엔진 브리지를 시작하지 못했습니다.",
            ErrorCode.BridgeStartTimeout => "번역 엔진 시작 시간이 초과되었습니다.",
            ErrorCode.BridgeProtocolError => "번역 엔진 브리지 통신 오류가 발생했습니다.",
            ErrorCode.BridgeCrashed => "번역 엔진 프로세스가 비정상 종료되었습니다.",
            ErrorCode.EngineStalled => "번역 엔진 응답이 장시간 멈췄습니다.",
            ErrorCode.Interrupted => "앱 종료로 번역이 중단되었습니다. [다시 번역]으로 재실행할 수 있습니다.",
            ErrorCode.CancelledByUser => "사용자가 번역을 취소했습니다.",
            _ => $"번역 오류 ({error.Code})"
        };
    }

    public static string? FormatDetail(TranslationError? error)
    {
        if (error is null || string.IsNullOrWhiteSpace(error.Detail)) return null;
        return error.Detail.Trim();
    }
}
