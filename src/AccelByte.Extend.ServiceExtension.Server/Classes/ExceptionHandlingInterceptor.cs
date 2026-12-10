// Copyright (c) 2022-2026 AccelByte Inc. All Rights Reserved.
// This is licensed software from AccelByte Inc, for limitations
// and restrictions contact your company contract manager.

using System;
using System.Threading.Tasks;

using Microsoft.Extensions.Logging;

using Grpc.Core;
using Grpc.Core.Interceptors;

using AccelByte.Extend.ServiceExtension.Server.Observability;

namespace AccelByte.Extend.ServiceExtension.Server
{
    public class ExceptionHandlingInterceptor : Interceptor
    {
        private readonly ILogger<ExceptionHandlingInterceptor> _Logger;

        public ExceptionHandlingInterceptor(ILogger<ExceptionHandlingInterceptor> logger)
        {
            _Logger = logger;
        }

        public override async Task<TResponse> UnaryServerHandler<TRequest, TResponse>(TRequest request, ServerCallContext context, UnaryServerMethod<TRequest, TResponse> continuation)
        {
            try
            {
                return await continuation(request, context);
            }
            catch (RpcException)
            {
                // Already handled: the code that threw it chose the status and reported the error
                // where it handled it. Rethrown unchanged, so a client error such as
                // Unauthenticated keeps its status instead of becoming Internal.
                throw;
            }
            catch (Exception x)
            {
                // Nothing handled this one, so it is reported here, once: the SERVER span is
                // marked as failed and one ERROR line is logged.
                Obs.RecordError(_Logger, x, "unhandled exception in gRPC method");
                // The detail goes back to the caller, so URLs in it are redacted.
                throw new RpcException(new Status(StatusCode.Internal, Obs.ErrorText(x)));
            }
        }
    }
}
