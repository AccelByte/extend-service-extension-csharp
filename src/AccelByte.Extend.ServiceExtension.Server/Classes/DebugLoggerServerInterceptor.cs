// Copyright (c) 2022-2026 AccelByte Inc. All Rights Reserved.
// This is licensed software from AccelByte Inc, for limitations
// and restrictions contact your company contract manager.

using System;
using System.Threading.Tasks;

using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Configuration;

using Grpc.Core;
using Grpc.Core.Interceptors;

namespace AccelByte.Extend.ServiceExtension.Server
{
    public class DebugLoggerServerInterceptor : Interceptor
    {
        private readonly ILogger _Logger;

        public DebugLoggerServerInterceptor(ILogger<DebugLoggerServerInterceptor> logger, IConfiguration appConfig)
        {
            _Logger = logger;
        }

        public override async Task<TResponse> UnaryServerHandler<TRequest, TResponse>(TRequest request, ServerCallContext context, UnaryServerMethod<TRequest, TResponse> continuation)
        {
            // Request and response headers are not logged: they include the caller's bearer token.
            // Errors are not logged here either: the code that handles an error reports it, once.
            _Logger.LogDebug("gRPC request started: {Method}", context.Method);

            var result = await continuation(request, context);

            _Logger.LogDebug("gRPC request completed: {Method}", context.Method);
            return result;
        }
    }
}
