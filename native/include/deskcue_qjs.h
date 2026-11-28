#ifndef DESKCUE_QJS_H
#define DESKCUE_QJS_H

#include <stddef.h>
#include <stdint.h>

#ifdef __cplusplus
extern "C" {
#endif

#if defined(_WIN32)
#  if defined(DESKCUE_QJS_EXPORTS)
#    define DESKCUE_QJS_API __declspec(dllexport)
#  else
#    define DESKCUE_QJS_API __declspec(dllimport)
#  endif
#else
#  define DESKCUE_QJS_API
#endif

#define DESKCUE_QJS_ABI_VERSION 1u

#define DESKCUE_QJS_OK                 0
#define DESKCUE_QJS_ERROR              1
#define DESKCUE_QJS_TIMEOUT            2
#define DESKCUE_QJS_OOM                3
#define DESKCUE_QJS_INVALID_ARGUMENT   4
#define DESKCUE_QJS_EXPORT_NOT_FOUND   5

#define DESKCUE_QJS_DEFAULT_MEMORY_LIMIT_BYTES (4u * 1024u * 1024u)
#define DESKCUE_QJS_DEFAULT_MAX_STACK_BYTES    (256u * 1024u)
#define DESKCUE_QJS_MAX_SOURCE_BYTES           (128u * 1024u)
#define DESKCUE_QJS_MAX_PAYLOAD_JSON_BYTES     (4u * 1024u * 1024u)
#define DESKCUE_QJS_MAX_RESULT_JSON_BYTES      (512u * 1024u)

DESKCUE_QJS_API uint32_t __cdecl deskcue_qjs_abi_version(void);

DESKCUE_QJS_API int32_t __cdecl deskcue_qjs_compile_module(
    const uint8_t *source_utf8,
    size_t source_len,
    const char *module_name_utf8,
    uint32_t timeout_ms,
    size_t memory_limit_bytes,
    uint8_t **out_bytecode,
    size_t *out_bytecode_len,
    uint8_t **out_exports_json_utf8,
    size_t *out_exports_json_len,
    uint8_t **out_error_utf8,
    size_t *out_error_len);

DESKCUE_QJS_API int32_t __cdecl deskcue_qjs_invoke_bytecode(
    const uint8_t *bytecode,
    size_t bytecode_len,
    const char *fn_name_utf8,
    int32_t require_export,
    const uint8_t *payload_json_utf8,
    size_t payload_json_len,
    uint32_t timeout_ms,
    size_t memory_limit_bytes,
    uint8_t **out_result_json_utf8,
    size_t *out_result_json_len,
    uint8_t **out_error_utf8,
    size_t *out_error_len);

DESKCUE_QJS_API void __cdecl deskcue_qjs_free_buffer(uint8_t *buffer);

#ifdef __cplusplus
}
#endif

#endif /* DESKCUE_QJS_H */
