using System;
using Amazon.Lambda;
using Amazon.Lambda.Model;
using System.Threading.Tasks;

namespace OpenDKPShared.Helpers
{
    /// <summary>
    /// Lambda helper function to call lambdas from within our own execution environment
    /// </summary>
    public static class LambdaHelper
    {
        /// <summary>
        /// Test seam: when set, replaces the real AWS invocation (function name, payload) => response.
        /// </summary>
        internal static Func<string, string, Task<InvokeResponse>> InvokeOverride { get; set; }

        /// <summary>
        /// Calls a lambda function async mode (Type.Event)
        /// </summary>
        /// <param name="pFunctionName">The name of the Lambda function to call</param>
        /// <param name="pPayload">The payload to send to the Lambda</param>
        /// <returns></returns>
        public static async Task<InvokeResponse> InvokeLambdaAsync(string pFunctionName, string pPayload)
        {
            if (InvokeOverride != null)
                return await InvokeOverride(pFunctionName, pPayload);

            // No explicit region: inside Lambda the SDK uses the function's own region (AWS_REGION).
            using (AmazonLambdaClient vClient = new AmazonLambdaClient())
            {
                InvokeRequest vRequest = new InvokeRequest
                {
                    FunctionName = pFunctionName,
                    InvocationType = InvocationType.Event,
                    Payload = pPayload
                };
                return await vClient.InvokeAsync(vRequest);
            }
        }
    }
}
