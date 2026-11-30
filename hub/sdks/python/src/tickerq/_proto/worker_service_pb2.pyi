from google.protobuf import timestamp_pb2 as _timestamp_pb2
from google.protobuf.internal import containers as _containers
from google.protobuf import descriptor as _descriptor
from google.protobuf import message as _message
from typing import ClassVar as _ClassVar, Iterable as _Iterable, Mapping as _Mapping, Optional as _Optional, Union as _Union

DESCRIPTOR: _descriptor.FileDescriptor

class WorkerEvent(_message.Message):
    __slots__ = ("hello", "node_hello", "direct_hello", "node_reply", "heartbeat", "execution_result", "ack", "add_time_tickers", "update_time_tickers", "remove_time_tickers", "insert_cron_tickers", "update_cron_tickers", "remove_cron_tickers", "update_time_ticker", "update_cron_occurrence", "update_time_tickers_unified", "get_time_ticker_request", "get_cron_occurrence_request", "log_line", "retry_scheduled")
    HELLO_FIELD_NUMBER: _ClassVar[int]
    NODE_HELLO_FIELD_NUMBER: _ClassVar[int]
    DIRECT_HELLO_FIELD_NUMBER: _ClassVar[int]
    NODE_REPLY_FIELD_NUMBER: _ClassVar[int]
    HEARTBEAT_FIELD_NUMBER: _ClassVar[int]
    EXECUTION_RESULT_FIELD_NUMBER: _ClassVar[int]
    ACK_FIELD_NUMBER: _ClassVar[int]
    ADD_TIME_TICKERS_FIELD_NUMBER: _ClassVar[int]
    UPDATE_TIME_TICKERS_FIELD_NUMBER: _ClassVar[int]
    REMOVE_TIME_TICKERS_FIELD_NUMBER: _ClassVar[int]
    INSERT_CRON_TICKERS_FIELD_NUMBER: _ClassVar[int]
    UPDATE_CRON_TICKERS_FIELD_NUMBER: _ClassVar[int]
    REMOVE_CRON_TICKERS_FIELD_NUMBER: _ClassVar[int]
    UPDATE_TIME_TICKER_FIELD_NUMBER: _ClassVar[int]
    UPDATE_CRON_OCCURRENCE_FIELD_NUMBER: _ClassVar[int]
    UPDATE_TIME_TICKERS_UNIFIED_FIELD_NUMBER: _ClassVar[int]
    GET_TIME_TICKER_REQUEST_FIELD_NUMBER: _ClassVar[int]
    GET_CRON_OCCURRENCE_REQUEST_FIELD_NUMBER: _ClassVar[int]
    LOG_LINE_FIELD_NUMBER: _ClassVar[int]
    RETRY_SCHEDULED_FIELD_NUMBER: _ClassVar[int]
    hello: Hello
    node_hello: NodeHello
    direct_hello: DirectWorkerHello
    node_reply: NodeReply
    heartbeat: Heartbeat
    execution_result: ExecutionResult
    ack: CommandAck
    add_time_tickers: AddTimeTickersRequest
    update_time_tickers: UpdateTimeTickersRequest
    remove_time_tickers: RemoveTimeTickersRequest
    insert_cron_tickers: InsertCronTickersRequest
    update_cron_tickers: UpdateCronTickersRequest
    remove_cron_tickers: RemoveCronTickersRequest
    update_time_ticker: UpdateTimeTickerRequest
    update_cron_occurrence: UpdateCronTickerOccurrenceRequest
    update_time_tickers_unified: UpdateTimeTickersUnifiedRequest
    get_time_ticker_request: GetTimeTickerRequestRequest
    get_cron_occurrence_request: GetCronTickerOccurrenceRequestRequest
    log_line: LogLine
    retry_scheduled: WorkerRetryScheduled
    def __init__(self, hello: _Optional[_Union[Hello, _Mapping]] = ..., node_hello: _Optional[_Union[NodeHello, _Mapping]] = ..., direct_hello: _Optional[_Union[DirectWorkerHello, _Mapping]] = ..., node_reply: _Optional[_Union[NodeReply, _Mapping]] = ..., heartbeat: _Optional[_Union[Heartbeat, _Mapping]] = ..., execution_result: _Optional[_Union[ExecutionResult, _Mapping]] = ..., ack: _Optional[_Union[CommandAck, _Mapping]] = ..., add_time_tickers: _Optional[_Union[AddTimeTickersRequest, _Mapping]] = ..., update_time_tickers: _Optional[_Union[UpdateTimeTickersRequest, _Mapping]] = ..., remove_time_tickers: _Optional[_Union[RemoveTimeTickersRequest, _Mapping]] = ..., insert_cron_tickers: _Optional[_Union[InsertCronTickersRequest, _Mapping]] = ..., update_cron_tickers: _Optional[_Union[UpdateCronTickersRequest, _Mapping]] = ..., remove_cron_tickers: _Optional[_Union[RemoveCronTickersRequest, _Mapping]] = ..., update_time_ticker: _Optional[_Union[UpdateTimeTickerRequest, _Mapping]] = ..., update_cron_occurrence: _Optional[_Union[UpdateCronTickerOccurrenceRequest, _Mapping]] = ..., update_time_tickers_unified: _Optional[_Union[UpdateTimeTickersUnifiedRequest, _Mapping]] = ..., get_time_ticker_request: _Optional[_Union[GetTimeTickerRequestRequest, _Mapping]] = ..., get_cron_occurrence_request: _Optional[_Union[GetCronTickerOccurrenceRequestRequest, _Mapping]] = ..., log_line: _Optional[_Union[LogLine, _Mapping]] = ..., retry_scheduled: _Optional[_Union[WorkerRetryScheduled, _Mapping]] = ...) -> None: ...

class SchedulerCommand(_message.Message):
    __slots__ = ("hello_ack", "node_call", "heartbeat", "disconnect", "execute_function", "trigger_resync", "remove_function", "cancel_execution", "operation_result", "bytes_result")
    HELLO_ACK_FIELD_NUMBER: _ClassVar[int]
    NODE_CALL_FIELD_NUMBER: _ClassVar[int]
    HEARTBEAT_FIELD_NUMBER: _ClassVar[int]
    DISCONNECT_FIELD_NUMBER: _ClassVar[int]
    EXECUTE_FUNCTION_FIELD_NUMBER: _ClassVar[int]
    TRIGGER_RESYNC_FIELD_NUMBER: _ClassVar[int]
    REMOVE_FUNCTION_FIELD_NUMBER: _ClassVar[int]
    CANCEL_EXECUTION_FIELD_NUMBER: _ClassVar[int]
    OPERATION_RESULT_FIELD_NUMBER: _ClassVar[int]
    BYTES_RESULT_FIELD_NUMBER: _ClassVar[int]
    hello_ack: HelloAck
    node_call: NodeCall
    heartbeat: Heartbeat
    disconnect: Disconnect
    execute_function: ExecuteFunction
    trigger_resync: TriggerResync
    remove_function: RemoveFunction
    cancel_execution: CancelExecution
    operation_result: OperationResult
    bytes_result: BytesResult
    def __init__(self, hello_ack: _Optional[_Union[HelloAck, _Mapping]] = ..., node_call: _Optional[_Union[NodeCall, _Mapping]] = ..., heartbeat: _Optional[_Union[Heartbeat, _Mapping]] = ..., disconnect: _Optional[_Union[Disconnect, _Mapping]] = ..., execute_function: _Optional[_Union[ExecuteFunction, _Mapping]] = ..., trigger_resync: _Optional[_Union[TriggerResync, _Mapping]] = ..., remove_function: _Optional[_Union[RemoveFunction, _Mapping]] = ..., cancel_execution: _Optional[_Union[CancelExecution, _Mapping]] = ..., operation_result: _Optional[_Union[OperationResult, _Mapping]] = ..., bytes_result: _Optional[_Union[BytesResult, _Mapping]] = ...) -> None: ...

class Hello(_message.Message):
    __slots__ = ("api_key", "node_name", "sdk_version", "max_concurrency", "nonce", "unix_seconds", "hmac_signature")
    API_KEY_FIELD_NUMBER: _ClassVar[int]
    NODE_NAME_FIELD_NUMBER: _ClassVar[int]
    SDK_VERSION_FIELD_NUMBER: _ClassVar[int]
    MAX_CONCURRENCY_FIELD_NUMBER: _ClassVar[int]
    NONCE_FIELD_NUMBER: _ClassVar[int]
    UNIX_SECONDS_FIELD_NUMBER: _ClassVar[int]
    HMAC_SIGNATURE_FIELD_NUMBER: _ClassVar[int]
    api_key: str
    node_name: str
    sdk_version: str
    max_concurrency: int
    nonce: str
    unix_seconds: int
    hmac_signature: str
    def __init__(self, api_key: _Optional[str] = ..., node_name: _Optional[str] = ..., sdk_version: _Optional[str] = ..., max_concurrency: _Optional[int] = ..., nonce: _Optional[str] = ..., unix_seconds: _Optional[int] = ..., hmac_signature: _Optional[str] = ...) -> None: ...

class HelloAck(_message.Message):
    __slots__ = ("worker_id", "environment_id", "application_id", "node_id", "node_secret")
    WORKER_ID_FIELD_NUMBER: _ClassVar[int]
    ENVIRONMENT_ID_FIELD_NUMBER: _ClassVar[int]
    APPLICATION_ID_FIELD_NUMBER: _ClassVar[int]
    NODE_ID_FIELD_NUMBER: _ClassVar[int]
    NODE_SECRET_FIELD_NUMBER: _ClassVar[int]
    worker_id: str
    environment_id: str
    application_id: str
    node_id: str
    node_secret: str
    def __init__(self, worker_id: _Optional[str] = ..., environment_id: _Optional[str] = ..., application_id: _Optional[str] = ..., node_id: _Optional[str] = ..., node_secret: _Optional[str] = ...) -> None: ...

class Heartbeat(_message.Message):
    __slots__ = ("unix_ms", "active_jobs", "queued_jobs")
    UNIX_MS_FIELD_NUMBER: _ClassVar[int]
    ACTIVE_JOBS_FIELD_NUMBER: _ClassVar[int]
    QUEUED_JOBS_FIELD_NUMBER: _ClassVar[int]
    unix_ms: int
    active_jobs: int
    queued_jobs: int
    def __init__(self, unix_ms: _Optional[int] = ..., active_jobs: _Optional[int] = ..., queued_jobs: _Optional[int] = ...) -> None: ...

class Disconnect(_message.Message):
    __slots__ = ("reason",)
    REASON_FIELD_NUMBER: _ClassVar[int]
    reason: str
    def __init__(self, reason: _Optional[str] = ...) -> None: ...

class ResultEnvelope(_message.Message):
    __slots__ = ("payload", "envelope_version", "media_type", "contract_id", "contract_type")
    PAYLOAD_FIELD_NUMBER: _ClassVar[int]
    ENVELOPE_VERSION_FIELD_NUMBER: _ClassVar[int]
    MEDIA_TYPE_FIELD_NUMBER: _ClassVar[int]
    CONTRACT_ID_FIELD_NUMBER: _ClassVar[int]
    CONTRACT_TYPE_FIELD_NUMBER: _ClassVar[int]
    payload: bytes
    envelope_version: int
    media_type: str
    contract_id: str
    contract_type: str
    def __init__(self, payload: _Optional[bytes] = ..., envelope_version: _Optional[int] = ..., media_type: _Optional[str] = ..., contract_id: _Optional[str] = ..., contract_type: _Optional[str] = ...) -> None: ...

class ExecuteFunction(_message.Message):
    __slots__ = ("run_id", "request_id", "ticker_id", "function_name", "type", "retry_count", "is_due", "scheduled_for", "request_payload", "retries", "retry_intervals_seconds", "parent_result", "parent_id")
    RUN_ID_FIELD_NUMBER: _ClassVar[int]
    REQUEST_ID_FIELD_NUMBER: _ClassVar[int]
    TICKER_ID_FIELD_NUMBER: _ClassVar[int]
    FUNCTION_NAME_FIELD_NUMBER: _ClassVar[int]
    TYPE_FIELD_NUMBER: _ClassVar[int]
    RETRY_COUNT_FIELD_NUMBER: _ClassVar[int]
    IS_DUE_FIELD_NUMBER: _ClassVar[int]
    SCHEDULED_FOR_FIELD_NUMBER: _ClassVar[int]
    REQUEST_PAYLOAD_FIELD_NUMBER: _ClassVar[int]
    RETRIES_FIELD_NUMBER: _ClassVar[int]
    RETRY_INTERVALS_SECONDS_FIELD_NUMBER: _ClassVar[int]
    PARENT_RESULT_FIELD_NUMBER: _ClassVar[int]
    PARENT_ID_FIELD_NUMBER: _ClassVar[int]
    run_id: str
    request_id: str
    ticker_id: str
    function_name: str
    type: int
    retry_count: int
    is_due: bool
    scheduled_for: _timestamp_pb2.Timestamp
    request_payload: bytes
    retries: int
    retry_intervals_seconds: _containers.RepeatedScalarFieldContainer[int]
    parent_result: ResultEnvelope
    parent_id: str
    def __init__(self, run_id: _Optional[str] = ..., request_id: _Optional[str] = ..., ticker_id: _Optional[str] = ..., function_name: _Optional[str] = ..., type: _Optional[int] = ..., retry_count: _Optional[int] = ..., is_due: bool = ..., scheduled_for: _Optional[_Union[_timestamp_pb2.Timestamp, _Mapping]] = ..., request_payload: _Optional[bytes] = ..., retries: _Optional[int] = ..., retry_intervals_seconds: _Optional[_Iterable[int]] = ..., parent_result: _Optional[_Union[ResultEnvelope, _Mapping]] = ..., parent_id: _Optional[str] = ...) -> None: ...

class ExecutionResult(_message.Message):
    __slots__ = ("retry_count", "request_id", "success", "error", "cancelled", "result")
    RETRY_COUNT_FIELD_NUMBER: _ClassVar[int]
    REQUEST_ID_FIELD_NUMBER: _ClassVar[int]
    SUCCESS_FIELD_NUMBER: _ClassVar[int]
    ERROR_FIELD_NUMBER: _ClassVar[int]
    CANCELLED_FIELD_NUMBER: _ClassVar[int]
    RESULT_FIELD_NUMBER: _ClassVar[int]
    retry_count: int
    request_id: str
    success: bool
    error: str
    cancelled: bool
    result: ResultEnvelope
    def __init__(self, retry_count: _Optional[int] = ..., request_id: _Optional[str] = ..., success: bool = ..., error: _Optional[str] = ..., cancelled: bool = ..., result: _Optional[_Union[ResultEnvelope, _Mapping]] = ...) -> None: ...

class TriggerResync(_message.Message):
    __slots__ = ("request_id",)
    REQUEST_ID_FIELD_NUMBER: _ClassVar[int]
    request_id: str
    def __init__(self, request_id: _Optional[str] = ...) -> None: ...

class RemoveFunction(_message.Message):
    __slots__ = ("request_id", "function_name")
    REQUEST_ID_FIELD_NUMBER: _ClassVar[int]
    FUNCTION_NAME_FIELD_NUMBER: _ClassVar[int]
    request_id: str
    function_name: str
    def __init__(self, request_id: _Optional[str] = ..., function_name: _Optional[str] = ...) -> None: ...

class CancelExecution(_message.Message):
    __slots__ = ("request_id", "ticker_id", "execution_request_id")
    REQUEST_ID_FIELD_NUMBER: _ClassVar[int]
    TICKER_ID_FIELD_NUMBER: _ClassVar[int]
    EXECUTION_REQUEST_ID_FIELD_NUMBER: _ClassVar[int]
    request_id: str
    ticker_id: str
    execution_request_id: str
    def __init__(self, request_id: _Optional[str] = ..., ticker_id: _Optional[str] = ..., execution_request_id: _Optional[str] = ...) -> None: ...

class CommandAck(_message.Message):
    __slots__ = ("request_id", "success", "error")
    REQUEST_ID_FIELD_NUMBER: _ClassVar[int]
    SUCCESS_FIELD_NUMBER: _ClassVar[int]
    ERROR_FIELD_NUMBER: _ClassVar[int]
    request_id: str
    success: bool
    error: str
    def __init__(self, request_id: _Optional[str] = ..., success: bool = ..., error: _Optional[str] = ...) -> None: ...

class AddTimeTickersRequest(_message.Message):
    __slots__ = ("request_id", "entities_json")
    REQUEST_ID_FIELD_NUMBER: _ClassVar[int]
    ENTITIES_JSON_FIELD_NUMBER: _ClassVar[int]
    request_id: str
    entities_json: bytes
    def __init__(self, request_id: _Optional[str] = ..., entities_json: _Optional[bytes] = ...) -> None: ...

class UpdateTimeTickersRequest(_message.Message):
    __slots__ = ("request_id", "entities_json")
    REQUEST_ID_FIELD_NUMBER: _ClassVar[int]
    ENTITIES_JSON_FIELD_NUMBER: _ClassVar[int]
    request_id: str
    entities_json: bytes
    def __init__(self, request_id: _Optional[str] = ..., entities_json: _Optional[bytes] = ...) -> None: ...

class RemoveTimeTickersRequest(_message.Message):
    __slots__ = ("request_id", "ids")
    REQUEST_ID_FIELD_NUMBER: _ClassVar[int]
    IDS_FIELD_NUMBER: _ClassVar[int]
    request_id: str
    ids: _containers.RepeatedScalarFieldContainer[str]
    def __init__(self, request_id: _Optional[str] = ..., ids: _Optional[_Iterable[str]] = ...) -> None: ...

class InsertCronTickersRequest(_message.Message):
    __slots__ = ("request_id", "entities_json")
    REQUEST_ID_FIELD_NUMBER: _ClassVar[int]
    ENTITIES_JSON_FIELD_NUMBER: _ClassVar[int]
    request_id: str
    entities_json: bytes
    def __init__(self, request_id: _Optional[str] = ..., entities_json: _Optional[bytes] = ...) -> None: ...

class UpdateCronTickersRequest(_message.Message):
    __slots__ = ("request_id", "entities_json")
    REQUEST_ID_FIELD_NUMBER: _ClassVar[int]
    ENTITIES_JSON_FIELD_NUMBER: _ClassVar[int]
    request_id: str
    entities_json: bytes
    def __init__(self, request_id: _Optional[str] = ..., entities_json: _Optional[bytes] = ...) -> None: ...

class RemoveCronTickersRequest(_message.Message):
    __slots__ = ("request_id", "ids")
    REQUEST_ID_FIELD_NUMBER: _ClassVar[int]
    IDS_FIELD_NUMBER: _ClassVar[int]
    request_id: str
    ids: _containers.RepeatedScalarFieldContainer[str]
    def __init__(self, request_id: _Optional[str] = ..., ids: _Optional[_Iterable[str]] = ...) -> None: ...

class UpdateTimeTickerRequest(_message.Message):
    __slots__ = ("request_id", "context")
    REQUEST_ID_FIELD_NUMBER: _ClassVar[int]
    CONTEXT_FIELD_NUMBER: _ClassVar[int]
    request_id: str
    context: FunctionContext
    def __init__(self, request_id: _Optional[str] = ..., context: _Optional[_Union[FunctionContext, _Mapping]] = ...) -> None: ...

class UpdateCronTickerOccurrenceRequest(_message.Message):
    __slots__ = ("request_id", "context")
    REQUEST_ID_FIELD_NUMBER: _ClassVar[int]
    CONTEXT_FIELD_NUMBER: _ClassVar[int]
    request_id: str
    context: FunctionContext
    def __init__(self, request_id: _Optional[str] = ..., context: _Optional[_Union[FunctionContext, _Mapping]] = ...) -> None: ...

class UpdateTimeTickersUnifiedRequest(_message.Message):
    __slots__ = ("request_id", "ids", "context")
    REQUEST_ID_FIELD_NUMBER: _ClassVar[int]
    IDS_FIELD_NUMBER: _ClassVar[int]
    CONTEXT_FIELD_NUMBER: _ClassVar[int]
    request_id: str
    ids: _containers.RepeatedScalarFieldContainer[str]
    context: FunctionContext
    def __init__(self, request_id: _Optional[str] = ..., ids: _Optional[_Iterable[str]] = ..., context: _Optional[_Union[FunctionContext, _Mapping]] = ...) -> None: ...

class GetTimeTickerRequestRequest(_message.Message):
    __slots__ = ("request_id", "ticker_id")
    REQUEST_ID_FIELD_NUMBER: _ClassVar[int]
    TICKER_ID_FIELD_NUMBER: _ClassVar[int]
    request_id: str
    ticker_id: str
    def __init__(self, request_id: _Optional[str] = ..., ticker_id: _Optional[str] = ...) -> None: ...

class GetCronTickerOccurrenceRequestRequest(_message.Message):
    __slots__ = ("request_id", "ticker_id")
    REQUEST_ID_FIELD_NUMBER: _ClassVar[int]
    TICKER_ID_FIELD_NUMBER: _ClassVar[int]
    request_id: str
    ticker_id: str
    def __init__(self, request_id: _Optional[str] = ..., ticker_id: _Optional[str] = ...) -> None: ...

class OperationResult(_message.Message):
    __slots__ = ("request_id", "success", "affected", "error")
    REQUEST_ID_FIELD_NUMBER: _ClassVar[int]
    SUCCESS_FIELD_NUMBER: _ClassVar[int]
    AFFECTED_FIELD_NUMBER: _ClassVar[int]
    ERROR_FIELD_NUMBER: _ClassVar[int]
    request_id: str
    success: bool
    affected: int
    error: str
    def __init__(self, request_id: _Optional[str] = ..., success: bool = ..., affected: _Optional[int] = ..., error: _Optional[str] = ...) -> None: ...

class BytesResult(_message.Message):
    __slots__ = ("request_id", "success", "found", "payload", "error")
    REQUEST_ID_FIELD_NUMBER: _ClassVar[int]
    SUCCESS_FIELD_NUMBER: _ClassVar[int]
    FOUND_FIELD_NUMBER: _ClassVar[int]
    PAYLOAD_FIELD_NUMBER: _ClassVar[int]
    ERROR_FIELD_NUMBER: _ClassVar[int]
    request_id: str
    success: bool
    found: bool
    payload: bytes
    error: str
    def __init__(self, request_id: _Optional[str] = ..., success: bool = ..., found: bool = ..., payload: _Optional[bytes] = ..., error: _Optional[str] = ...) -> None: ...

class WorkerRetryScheduled(_message.Message):
    __slots__ = ("dispatch_id", "attempt", "delay_seconds")
    DISPATCH_ID_FIELD_NUMBER: _ClassVar[int]
    ATTEMPT_FIELD_NUMBER: _ClassVar[int]
    DELAY_SECONDS_FIELD_NUMBER: _ClassVar[int]
    dispatch_id: str
    attempt: int
    delay_seconds: int
    def __init__(self, dispatch_id: _Optional[str] = ..., attempt: _Optional[int] = ..., delay_seconds: _Optional[int] = ...) -> None: ...

class LogLine(_message.Message):
    __slots__ = ("ticker_id", "ticker_type", "unix_ms", "level", "source", "message", "category", "function_name", "dispatch_id")
    TICKER_ID_FIELD_NUMBER: _ClassVar[int]
    TICKER_TYPE_FIELD_NUMBER: _ClassVar[int]
    UNIX_MS_FIELD_NUMBER: _ClassVar[int]
    LEVEL_FIELD_NUMBER: _ClassVar[int]
    SOURCE_FIELD_NUMBER: _ClassVar[int]
    MESSAGE_FIELD_NUMBER: _ClassVar[int]
    CATEGORY_FIELD_NUMBER: _ClassVar[int]
    FUNCTION_NAME_FIELD_NUMBER: _ClassVar[int]
    DISPATCH_ID_FIELD_NUMBER: _ClassVar[int]
    ticker_id: str
    ticker_type: int
    unix_ms: int
    level: int
    source: str
    message: str
    category: str
    function_name: str
    dispatch_id: str
    def __init__(self, ticker_id: _Optional[str] = ..., ticker_type: _Optional[int] = ..., unix_ms: _Optional[int] = ..., level: _Optional[int] = ..., source: _Optional[str] = ..., message: _Optional[str] = ..., category: _Optional[str] = ..., function_name: _Optional[str] = ..., dispatch_id: _Optional[str] = ...) -> None: ...

class FunctionContext(_message.Message):
    __slots__ = ("function_name", "ticker_id", "parent_id", "type", "retries", "retry_count", "status", "elapsed_time_ms", "exception_details", "executed_at", "retry_intervals", "release_lock", "execution_time", "run_condition", "parameters_to_update")
    FUNCTION_NAME_FIELD_NUMBER: _ClassVar[int]
    TICKER_ID_FIELD_NUMBER: _ClassVar[int]
    PARENT_ID_FIELD_NUMBER: _ClassVar[int]
    TYPE_FIELD_NUMBER: _ClassVar[int]
    RETRIES_FIELD_NUMBER: _ClassVar[int]
    RETRY_COUNT_FIELD_NUMBER: _ClassVar[int]
    STATUS_FIELD_NUMBER: _ClassVar[int]
    ELAPSED_TIME_MS_FIELD_NUMBER: _ClassVar[int]
    EXCEPTION_DETAILS_FIELD_NUMBER: _ClassVar[int]
    EXECUTED_AT_FIELD_NUMBER: _ClassVar[int]
    RETRY_INTERVALS_FIELD_NUMBER: _ClassVar[int]
    RELEASE_LOCK_FIELD_NUMBER: _ClassVar[int]
    EXECUTION_TIME_FIELD_NUMBER: _ClassVar[int]
    RUN_CONDITION_FIELD_NUMBER: _ClassVar[int]
    PARAMETERS_TO_UPDATE_FIELD_NUMBER: _ClassVar[int]
    function_name: str
    ticker_id: str
    parent_id: str
    type: int
    retries: int
    retry_count: int
    status: int
    elapsed_time_ms: int
    exception_details: str
    executed_at: _timestamp_pb2.Timestamp
    retry_intervals: _containers.RepeatedScalarFieldContainer[int]
    release_lock: bool
    execution_time: _timestamp_pb2.Timestamp
    run_condition: int
    parameters_to_update: _containers.RepeatedScalarFieldContainer[str]
    def __init__(self, function_name: _Optional[str] = ..., ticker_id: _Optional[str] = ..., parent_id: _Optional[str] = ..., type: _Optional[int] = ..., retries: _Optional[int] = ..., retry_count: _Optional[int] = ..., status: _Optional[int] = ..., elapsed_time_ms: _Optional[int] = ..., exception_details: _Optional[str] = ..., executed_at: _Optional[_Union[_timestamp_pb2.Timestamp, _Mapping]] = ..., retry_intervals: _Optional[_Iterable[int]] = ..., release_lock: bool = ..., execution_time: _Optional[_Union[_timestamp_pb2.Timestamp, _Mapping]] = ..., run_condition: _Optional[int] = ..., parameters_to_update: _Optional[_Iterable[str]] = ...) -> None: ...

class NodeHello(_message.Message):
    __slots__ = ("api_key", "manifest_json", "runtime_version")
    API_KEY_FIELD_NUMBER: _ClassVar[int]
    MANIFEST_JSON_FIELD_NUMBER: _ClassVar[int]
    RUNTIME_VERSION_FIELD_NUMBER: _ClassVar[int]
    api_key: str
    manifest_json: bytes
    runtime_version: str
    def __init__(self, api_key: _Optional[str] = ..., manifest_json: _Optional[bytes] = ..., runtime_version: _Optional[str] = ...) -> None: ...

class DirectWorkerHello(_message.Message):
    __slots__ = ("api_key", "manifest_json", "runtime_version", "runtime")
    API_KEY_FIELD_NUMBER: _ClassVar[int]
    MANIFEST_JSON_FIELD_NUMBER: _ClassVar[int]
    RUNTIME_VERSION_FIELD_NUMBER: _ClassVar[int]
    RUNTIME_FIELD_NUMBER: _ClassVar[int]
    api_key: str
    manifest_json: bytes
    runtime_version: str
    runtime: str
    def __init__(self, api_key: _Optional[str] = ..., manifest_json: _Optional[bytes] = ..., runtime_version: _Optional[str] = ..., runtime: _Optional[str] = ...) -> None: ...

class NodeCall(_message.Message):
    __slots__ = ("request_id", "path", "body", "headers")
    class HeadersEntry(_message.Message):
        __slots__ = ("key", "value")
        KEY_FIELD_NUMBER: _ClassVar[int]
        VALUE_FIELD_NUMBER: _ClassVar[int]
        key: str
        value: str
        def __init__(self, key: _Optional[str] = ..., value: _Optional[str] = ...) -> None: ...
    REQUEST_ID_FIELD_NUMBER: _ClassVar[int]
    PATH_FIELD_NUMBER: _ClassVar[int]
    BODY_FIELD_NUMBER: _ClassVar[int]
    HEADERS_FIELD_NUMBER: _ClassVar[int]
    request_id: str
    path: str
    body: bytes
    headers: _containers.ScalarMap[str, str]
    def __init__(self, request_id: _Optional[str] = ..., path: _Optional[str] = ..., body: _Optional[bytes] = ..., headers: _Optional[_Mapping[str, str]] = ...) -> None: ...

class NodeReply(_message.Message):
    __slots__ = ("request_id", "status", "body", "headers")
    class HeadersEntry(_message.Message):
        __slots__ = ("key", "value")
        KEY_FIELD_NUMBER: _ClassVar[int]
        VALUE_FIELD_NUMBER: _ClassVar[int]
        key: str
        value: str
        def __init__(self, key: _Optional[str] = ..., value: _Optional[str] = ...) -> None: ...
    REQUEST_ID_FIELD_NUMBER: _ClassVar[int]
    STATUS_FIELD_NUMBER: _ClassVar[int]
    BODY_FIELD_NUMBER: _ClassVar[int]
    HEADERS_FIELD_NUMBER: _ClassVar[int]
    request_id: str
    status: int
    body: bytes
    headers: _containers.ScalarMap[str, str]
    def __init__(self, request_id: _Optional[str] = ..., status: _Optional[int] = ..., body: _Optional[bytes] = ..., headers: _Optional[_Mapping[str, str]] = ...) -> None: ...
