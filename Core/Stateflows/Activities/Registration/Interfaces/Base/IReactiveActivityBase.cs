using System.Collections.Generic;
using System.Diagnostics;
using Stateflows.Activities.Extensions;
using Stateflows.Activities.Registration.Builders;
using Stateflows.Activities.Registration.Interfaces.Internal;
using Stateflows.Common;
using Stateflows.Payloads;

namespace Stateflows.Activities.Registration.Interfaces.Base
{
    /// <summary>Adds structured and parallel activity nodes using reactive graph-building callbacks.</summary>
    /// <typeparam name="TReturn">Fluent builder type returned after this Activity element is configured.</typeparam>
    /// <remarks>Reactive activities define their nested graph at registration time through builder delegates.</remarks>
    /// <seealso href="https://github.com/Stateflows/framework/wiki/5.5.2.1.15.-Structured-Activity-Node" />
    public interface IReactiveActivityBase<out TReturn> : IActivityActionBase<TReturn>
    {
        #region AddStructuredActivity
        /// <summary>Adds a nested Activity node with its own graph and boundary nodes.</summary>
        /// <param name="actionNodeName">Registered name of this node in its containing Activity scope.</param>
        /// <param name="buildAction">Callback configuring the nested reactive Activity's graph. Its builder is scoped to
        /// the node or flow, not the enclosing Activity.</param>
        /// <returns>The current builder.</returns>
        /// <seealso href="https://github.com/Stateflows/framework/wiki/5.5.2.1.15.-Structured-Activity-Node" />
        TReturn AddStructuredActivity(string actionNodeName, ReactiveStructuredActivityBuildAction buildAction);
        
        /// <summary>Adds a nested Activity node with its own graph and boundary nodes.</summary>
        /// <typeparam name="TStructuredActivity">Typed node implementation implementing
        /// <see cref="IStructuredActivityNode" />.</typeparam>
        /// <param name="buildAction">Optional callback configuring the element selected by this registration method.
        /// </param>
        /// <returns>The current builder.</returns>
        /// <seealso href="https://github.com/Stateflows/framework/wiki/5.5.2.1.15.-Structured-Activity-Node" />
        [DebuggerHidden]
        public TReturn AddStructuredActivity<TStructuredActivity>(ReactiveStructuredActivityBuildAction buildAction = null)
            where TStructuredActivity : class, IStructuredActivityNode
            => AddStructuredActivity<TStructuredActivity>(ActivityNode<TStructuredActivity>.Name, buildAction);

        /// <summary>Adds a nested Activity node with its own graph and boundary nodes.</summary>
        /// <typeparam name="TStructuredActivity">Typed node implementation implementing
        /// <see cref="IStructuredActivityNode" />.</typeparam>
        /// <param name="structuredActivityName">Registered name of this node in its containing Activity scope.</param>
        /// <param name="buildAction">Optional callback configuring the element selected by this registration method.
        /// </param>
        /// <returns>The current builder.</returns>
        /// <seealso href="https://github.com/Stateflows/framework/wiki/5.5.2.1.15.-Structured-Activity-Node" />
        [DebuggerHidden]
        public TReturn AddStructuredActivity<TStructuredActivity>(string structuredActivityName, ReactiveStructuredActivityBuildAction buildAction = null)
            where TStructuredActivity : class, IStructuredActivityNode
        {
            var result = AddStructuredActivity(
                structuredActivityName,
                b =>
                {
                    var builder = (StructuredActivityBuilder)b;
                    builder.AddStructuredActivityEvents<TStructuredActivity>();
                    builder.Node.ScanForDeclaredTypes(typeof(TStructuredActivity));
                    buildAction?.Invoke(b);
                }
            );

            var graph = ((IGraphBuilder)this).Graph;
            graph.AllNamedNodes[structuredActivityName].ImplementationType = typeof(TStructuredActivity);
        graph.AllNamedNodes[structuredActivityName].OperationTypes[(ActivityOperationKind.Execute, graph.AllNamedNodes[structuredActivityName].Action.Actions.Count - 1)] = typeof(TStructuredActivity);

            return result;
        }

        /// <summary>Adds a nested Activity node with its own graph and boundary nodes.</summary>
        /// <param name="buildAction">Callback configuring the nested reactive Activity's graph. Its builder is scoped to
        /// the node or flow, not the enclosing Activity.</param>
        /// <returns>The current builder.</returns>
        /// <seealso href="https://github.com/Stateflows/framework/wiki/5.5.2.1.15.-Structured-Activity-Node" />
        [DebuggerHidden]
        public TReturn AddStructuredActivity(ReactiveStructuredActivityBuildAction buildAction)
            => AddStructuredActivity(StructuredActivityNode.Name, buildAction);
        #endregion
        
        #region AddParallelActivity
        /// <summary>Adds a nested Activity node that processes token work items in chunks.</summary>
        /// <typeparam name="TParallelizationToken">Token type identifying each unit of parallel work.</typeparam>
        /// <param name="actionNodeName">Registered name of this node in its containing Activity scope.</param>
        /// <param name="buildAction">Callback configuring the Activity graph applied to each token chunk. Its builder is
        /// scoped to the node or flow, not the enclosing Activity.</param>
        /// <param name="chunkSize">Maximum number of parallelization tokens processed in one chunk.</param>
        /// <returns>The current builder.</returns>
        /// <seealso href="https://github.com/Stateflows/framework/wiki/5.5.2.1.15.-Structured-Activity-Node" />
        /// <param name="maxConcurrency">Maximum active partitions per invocation; -1 means unlimited.</param>
        TReturn AddParallelActivity<TParallelizationToken>(string actionNodeName, ParallelActivityBuildAction buildAction, int chunkSize = 1, int maxConcurrency = -1);
        
        /// <summary>Adds a nested Activity node that processes token work items in chunks.</summary>
        /// <typeparam name="TParallelizationToken">Token type identifying each unit of parallel work.</typeparam>
        /// <typeparam name="TParallelActivity">Typed node implementation implementing
        /// <see cref="IStructuredActivityNode" />.</typeparam>
        /// <param name="buildAction">Optional callback configuring the element selected by this registration method.
        /// </param>
        /// <param name="chunkSize">Maximum number of parallelization tokens processed in one chunk.</param>
        /// <returns>The current builder.</returns>
        /// <seealso href="https://github.com/Stateflows/framework/wiki/5.5.2.1.15.-Structured-Activity-Node" />
        /// <param name="maxConcurrency">Maximum active partitions per invocation; -1 means unlimited.</param>
        [DebuggerHidden]
        public TReturn AddParallelActivity<TParallelizationToken, TParallelActivity>(ParallelActivityBuildAction buildAction = null, int chunkSize = 1, int maxConcurrency = -1)
            where TParallelActivity : class, IStructuredActivityNode
            => AddParallelActivity<TParallelizationToken, TParallelActivity>(ActivityNode<TParallelActivity>.Name, buildAction, chunkSize, maxConcurrency);

        /// <summary>Adds a nested Activity node that processes token work items in chunks.</summary>
        /// <typeparam name="TParallelizationToken">Token type identifying each unit of parallel work.</typeparam>
        /// <typeparam name="TParallelActivity">Typed node implementation implementing
        /// <see cref="IStructuredActivityNode" />.</typeparam>
        /// <param name="structuredActivityName">Registered name of this node in its containing Activity scope.</param>
        /// <param name="buildAction">Optional callback configuring the element selected by this registration method.
        /// </param>
        /// <param name="chunkSize">Maximum number of parallelization tokens processed in one chunk.</param>
        /// <returns>The current builder.</returns>
        /// <seealso href="https://github.com/Stateflows/framework/wiki/5.5.2.1.15.-Structured-Activity-Node" />
        /// <param name="maxConcurrency">Maximum active partitions per invocation; -1 means unlimited.</param>
        [DebuggerHidden]
        public TReturn AddParallelActivity<TParallelizationToken, TParallelActivity>(string structuredActivityName, ParallelActivityBuildAction buildAction = null, int chunkSize = 1, int maxConcurrency = -1)
            where TParallelActivity : class, IStructuredActivityNode
        {
            var result = AddParallelActivity<TParallelizationToken>(
                structuredActivityName,
                b =>
                {
                    var builder = (StructuredActivityBuilder)b;
                    builder.AddStructuredActivityEvents<TParallelActivity>();
                    builder.Node.ScanForDeclaredTypes(typeof(TParallelActivity));
                    buildAction?.Invoke(b);
                },
                chunkSize, maxConcurrency
            );

            var graph = ((IGraphBuilder)this).Graph;
            graph.AllNamedNodes[structuredActivityName].ImplementationType = typeof(TParallelActivity);
        graph.AllNamedNodes[structuredActivityName].OperationTypes[(ActivityOperationKind.Execute, graph.AllNamedNodes[structuredActivityName].Action.Actions.Count - 1)] = typeof(TParallelActivity);

            return result;
        }

        /// <summary>Adds a nested Activity node that processes token work items in chunks.</summary>
        /// <typeparam name="TParallelizationToken">Token type identifying each unit of parallel work.</typeparam>
        /// <param name="buildAction">Callback configuring the Activity graph applied to each token chunk. Its builder is
        /// scoped to the node or flow, not the enclosing Activity.</param>
        /// <param name="chunkSize">Maximum number of parallelization tokens processed in one chunk.</param>
        /// <returns>The current builder.</returns>
        /// <seealso href="https://github.com/Stateflows/framework/wiki/5.5.2.1.15.-Structured-Activity-Node" />
        /// <param name="maxConcurrency">Maximum active partitions per invocation; -1 means unlimited.</param>
        [DebuggerHidden]
        public TReturn AddParallelActivity<TParallelizationToken>(ParallelActivityBuildAction buildAction, int chunkSize = 1, int maxConcurrency = -1)
            => AddParallelActivity<TParallelizationToken>(ParallelActivityNode<TParallelizationToken>.Name, buildAction, chunkSize, maxConcurrency);

        /// <summary>Adds a parallel activity for payload tokens with the specified names.</summary>
        /// <param name="parallelizationTokenNames">Nonempty set of payload token names identifying work items. Names
        /// must be distinct and cannot be null, empty, or whitespace.</param>
        /// <param name="actionNodeName">Registered name of this node in the containing activity scope.</param>
        /// <param name="buildAction">Callback configuring the nested activity graph applied to each token chunk, not
        /// the enclosing activity.</param>
        /// <param name="chunkSize">Maximum number of parallelization tokens processed in one partition; defaults to
        /// one.</param>
        /// <param name="maxConcurrency">Maximum active parallel partitions per invocation; -1 means unlimited.</param>
        /// <returns>The current builder for continued configuration.</returns>
        /// <seealso href="https://github.com/Stateflows/framework/wiki/5.5.2.1.15.-Structured-Activity-Node" />
        public TReturn AddPayloadParallelActivity(IReadOnlyList<string> parallelizationTokenNames, string actionNodeName,
            ParallelActivityBuildAction buildAction, int chunkSize = 1, int maxConcurrency = -1)
            => PayloadFlowScope.With(parallelizationTokenNames, nameof(parallelizationTokenNames),
                () => AddParallelActivity<Payload>(actionNodeName, buildAction, chunkSize, maxConcurrency));

        /// <summary>Adds a parallel activity for payload tokens with the specified names and the default node
        /// name.</summary>
        /// <param name="parallelizationTokenNames">Nonempty set of payload token names identifying work items. Names
        /// must be distinct and cannot be null, empty, or whitespace.</param>
        /// <param name="buildAction">Callback configuring the nested activity graph applied to each token chunk, not
        /// the enclosing activity.</param>
        /// <param name="chunkSize">Maximum number of parallelization tokens processed in one partition; defaults to
        /// one.</param>
        /// <param name="maxConcurrency">Maximum active parallel partitions per invocation; -1 means unlimited.</param>
        /// <returns>The current builder for continued configuration.</returns>
        /// <seealso href="https://github.com/Stateflows/framework/wiki/5.5.2.1.15.-Structured-Activity-Node" />
        public TReturn AddPayloadParallelActivity(IReadOnlyList<string> parallelizationTokenNames, ParallelActivityBuildAction buildAction,
            int chunkSize = 1, int maxConcurrency = -1)
            => AddPayloadParallelActivity(parallelizationTokenNames, ParallelActivityNode.GetName(parallelizationTokenNames),
                buildAction, chunkSize, maxConcurrency);

        /// <summary>Adds a typed parallel activity implementation for the specified payload token names.</summary>
        /// <typeparam name="TParallelActivity">Structured activity implementation executed for each parallel token
        /// chunk.</typeparam>
        /// <param name="parallelizationTokenNames">Nonempty set of payload token names identifying work items. Names
        /// must be distinct and cannot be null, empty, or whitespace.</param>
        /// <param name="actionNodeName">Registered name of this node in the containing activity scope.</param>
        /// <param name="buildAction">Optional callback configuring the nested activity graph applied to each token
        /// chunk, not the enclosing activity.</param>
        /// <param name="chunkSize">Maximum number of parallelization tokens processed in one partition; defaults to
        /// one.</param>
        /// <param name="maxConcurrency">Maximum active parallel partitions per invocation; -1 means unlimited.</param>
        /// <returns>The current builder for continued configuration.</returns>
        /// <seealso href="https://github.com/Stateflows/framework/wiki/5.5.2.1.15.-Structured-Activity-Node" />
        public TReturn AddPayloadParallelActivity<TParallelActivity>(IReadOnlyList<string> parallelizationTokenNames,
            string actionNodeName, ParallelActivityBuildAction buildAction = null, int chunkSize = 1, int maxConcurrency = -1)
            where TParallelActivity : class, IStructuredActivityNode
            => PayloadFlowScope.With(parallelizationTokenNames, nameof(parallelizationTokenNames),
                () => AddParallelActivity<Payload, TParallelActivity>(actionNodeName, buildAction, chunkSize, maxConcurrency));

        /// <summary>Adds a typed parallel activity implementation for the specified payload token names.</summary>
        /// <typeparam name="TParallelActivity">Structured activity implementation executed for each parallel token
        /// chunk.</typeparam>
        /// <param name="parallelizationTokenNames">Nonempty set of payload token names identifying work items. Names
        /// must be distinct and cannot be null, empty, or whitespace.</param>
        /// <param name="buildAction">Optional callback configuring the nested activity graph applied to each token
        /// chunk, not the enclosing activity.</param>
        /// <param name="chunkSize">Maximum number of parallelization tokens processed in one partition; defaults to
        /// one.</param>
        /// <param name="maxConcurrency">Maximum active parallel partitions per invocation; -1 means unlimited.</param>
        /// <returns>The current builder for continued configuration.</returns>
        /// <seealso href="https://github.com/Stateflows/framework/wiki/5.5.2.1.15.-Structured-Activity-Node" />
        public TReturn AddPayloadParallelActivity<TParallelActivity>(IReadOnlyList<string> parallelizationTokenNames,
            ParallelActivityBuildAction buildAction = null, int chunkSize = 1, int maxConcurrency = -1)
            where TParallelActivity : class, IStructuredActivityNode
            => PayloadFlowScope.With(parallelizationTokenNames, nameof(parallelizationTokenNames),
                () => AddParallelActivity<Payload, TParallelActivity>(buildAction, chunkSize, maxConcurrency));
        #endregion
        
        #region AddIterativeActivity
        /// <summary>Adds a nested Activity node that repeatedly processes token work items in chunks.</summary>
        /// <typeparam name="TToken">Token type carried by the object flow.</typeparam>
        /// <param name="actionNodeName">Registered name of this node in its containing Activity scope.</param>
        /// <param name="buildAction">Callback configuring the Activity graph applied to each iteration chunk. Its builder
        /// is scoped to the node or flow, not the enclosing Activity.</param>
        /// <param name="chunkSize">Maximum number of iteration tokens processed in one chunk.</param>
        /// <returns>The current builder.</returns>
        /// <seealso href="https://github.com/Stateflows/framework/wiki/5.5.2.1.15.-Structured-Activity-Node" />
        TReturn AddIterativeActivity<TToken>(string actionNodeName, IterativeActivityBuildAction buildAction, int chunkSize = 1);
        
        /// <summary>Adds a nested Activity node that repeatedly processes token work items in chunks.</summary>
        /// <typeparam name="TIterationToken">Token type processed by each iteration.</typeparam>
        /// <typeparam name="TIterativeActivity">Typed node implementation implementing
        /// <see cref="IStructuredActivityNode" />.</typeparam>
        /// <param name="buildAction">Optional callback configuring the element selected by this registration method.
        /// </param>
        /// <param name="chunkSize">Maximum number of iteration tokens processed in one chunk.</param>
        /// <returns>The current builder.</returns>
        /// <seealso href="https://github.com/Stateflows/framework/wiki/5.5.2.1.15.-Structured-Activity-Node" />
        [DebuggerHidden]
        public TReturn AddIterativeActivity<TIterationToken, TIterativeActivity>(IterativeActivityBuildAction buildAction = null, int chunkSize = 1)
            where TIterativeActivity : class, IStructuredActivityNode
            => AddIterativeActivity<TIterationToken, TIterativeActivity>(ActivityNode<TIterativeActivity>.Name, buildAction, chunkSize);

        /// <summary>Adds a nested Activity node that repeatedly processes token work items in chunks.</summary>
        /// <typeparam name="TIterationToken">Token type processed by each iteration.</typeparam>
        /// <typeparam name="TIterativeActivity">Typed node implementation implementing
        /// <see cref="IStructuredActivityNode" />.</typeparam>
        /// <param name="structuredActivityName">Registered name of this node in its containing Activity scope.</param>
        /// <param name="buildAction">Optional callback configuring the element selected by this registration method.
        /// </param>
        /// <param name="chunkSize">Maximum number of iteration tokens processed in one chunk.</param>
        /// <returns>The current builder.</returns>
        /// <seealso href="https://github.com/Stateflows/framework/wiki/5.5.2.1.15.-Structured-Activity-Node" />
        [DebuggerHidden]
        public TReturn AddIterativeActivity<TIterationToken, TIterativeActivity>(string structuredActivityName, IterativeActivityBuildAction buildAction = null, int chunkSize = 1)
            where TIterativeActivity : class, IStructuredActivityNode
        {
            var result = AddIterativeActivity<TIterationToken>(
                structuredActivityName,
                b =>
                {
                    var builder = (StructuredActivityBuilder)b;
                    builder.AddStructuredActivityEvents<TIterativeActivity>();
                    builder.Node.ScanForDeclaredTypes(typeof(TIterativeActivity));
                    buildAction?.Invoke(b);
                },
                chunkSize
            );

        var graph = ((IGraphBuilder)this).Graph;
        graph.AllNamedNodes[structuredActivityName].ImplementationType = typeof(TIterativeActivity);
        graph.AllNamedNodes[structuredActivityName].OperationTypes[(ActivityOperationKind.Execute, graph.AllNamedNodes[structuredActivityName].Action.Actions.Count - 1)] = typeof(TIterativeActivity);

        return result;
    }
        
        /// <summary>Adds a nested Activity node that repeatedly processes token work items in chunks.</summary>
        /// <typeparam name="TIterationToken">Token type processed by each iteration.</typeparam>
        /// <param name="buildAction">Callback configuring the Activity graph applied to each iteration chunk. Its builder
        /// is scoped to the node or flow, not the enclosing Activity.</param>
        /// <param name="chunkSize">Maximum number of iteration tokens processed in one chunk.</param>
        /// <returns>The current builder.</returns>
        /// <seealso href="https://github.com/Stateflows/framework/wiki/5.5.2.1.15.-Structured-Activity-Node" />
        [DebuggerHidden]
        public TReturn AddIterativeActivity<TIterationToken>(IterativeActivityBuildAction buildAction, int chunkSize = 1)
            => AddIterativeActivity<TIterationToken>(IterativeActivityNode<TIterationToken>.Name, buildAction, chunkSize);

        /// <summary>Adds an iterative activity for payload tokens with the specified names.</summary>
        /// <param name="iterationTokenNames">Nonempty set of payload token names identifying work items. Names must be
        /// distinct and cannot be null, empty, or whitespace.</param>
        /// <param name="actionNodeName">Registered name of this node in the containing activity scope.</param>
        /// <param name="buildAction">Callback configuring the nested activity graph applied to each token chunk, not
        /// the enclosing activity.</param>
        /// <param name="chunkSize">Maximum number of iteration tokens processed in one chunk; defaults to one.</param>
        /// <returns>The current builder for continued configuration.</returns>
        /// <seealso href="https://github.com/Stateflows/framework/wiki/5.5.2.1.15.-Structured-Activity-Node" />
        public TReturn AddPayloadIterativeActivity(IReadOnlyList<string> iterationTokenNames, string actionNodeName,
            IterativeActivityBuildAction buildAction, int chunkSize = 1)
            => PayloadFlowScope.With(iterationTokenNames, nameof(iterationTokenNames),
                () => AddIterativeActivity<Payload>(actionNodeName, buildAction, chunkSize));

        /// <summary>Adds an iterative activity for payload tokens with the specified names and the default node
        /// name.</summary>
        /// <param name="iterationTokenNames">Nonempty set of payload token names identifying work items. Names must be
        /// distinct and cannot be null, empty, or whitespace.</param>
        /// <param name="buildAction">Callback configuring the nested activity graph applied to each token chunk, not
        /// the enclosing activity.</param>
        /// <param name="chunkSize">Maximum number of iteration tokens processed in one chunk; defaults to one.</param>
        /// <returns>The current builder for continued configuration.</returns>
        /// <seealso href="https://github.com/Stateflows/framework/wiki/5.5.2.1.15.-Structured-Activity-Node" />
        public TReturn AddPayloadIterativeActivity(IReadOnlyList<string> iterationTokenNames,
            IterativeActivityBuildAction buildAction, int chunkSize = 1)
            => AddPayloadIterativeActivity(iterationTokenNames, IterativeActivityNode.GetName(iterationTokenNames), buildAction, chunkSize);

        /// <summary>Adds a typed iterative activity implementation for the specified payload token names.</summary>
        /// <typeparam name="TIterativeActivity">Structured activity implementation executed for each iteration
        /// chunk.</typeparam>
        /// <param name="iterationTokenNames">Nonempty set of payload token names identifying work items. Names must be
        /// distinct and cannot be null, empty, or whitespace.</param>
        /// <param name="actionNodeName">Registered name of this node in the containing activity scope.</param>
        /// <param name="buildAction">Optional callback configuring the nested activity graph applied to each token
        /// chunk, not the enclosing activity.</param>
        /// <param name="chunkSize">Maximum number of iteration tokens processed in one chunk; defaults to one.</param>
        /// <returns>The current builder for continued configuration.</returns>
        /// <seealso href="https://github.com/Stateflows/framework/wiki/5.5.2.1.15.-Structured-Activity-Node" />
        public TReturn AddPayloadIterativeActivity<TIterativeActivity>(IReadOnlyList<string> iterationTokenNames,
            string actionNodeName, IterativeActivityBuildAction buildAction = null, int chunkSize = 1)
            where TIterativeActivity : class, IStructuredActivityNode
            => PayloadFlowScope.With(iterationTokenNames, nameof(iterationTokenNames),
                () => AddIterativeActivity<Payload, TIterativeActivity>(actionNodeName, buildAction, chunkSize));

        /// <summary>Adds a typed iterative activity implementation for the specified payload token names.</summary>
        /// <typeparam name="TIterativeActivity">Structured activity implementation executed for each iteration
        /// chunk.</typeparam>
        /// <param name="iterationTokenNames">Nonempty set of payload token names identifying work items. Names must be
        /// distinct and cannot be null, empty, or whitespace.</param>
        /// <param name="buildAction">Optional callback configuring the nested activity graph applied to each token
        /// chunk, not the enclosing activity.</param>
        /// <param name="chunkSize">Maximum number of iteration tokens processed in one chunk; defaults to one.</param>
        /// <returns>The current builder for continued configuration.</returns>
        /// <seealso href="https://github.com/Stateflows/framework/wiki/5.5.2.1.15.-Structured-Activity-Node" />
        public TReturn AddPayloadIterativeActivity<TIterativeActivity>(IReadOnlyList<string> iterationTokenNames,
            IterativeActivityBuildAction buildAction = null, int chunkSize = 1)
            where TIterativeActivity : class, IStructuredActivityNode
            => PayloadFlowScope.With(iterationTokenNames, nameof(iterationTokenNames),
                () => AddIterativeActivity<Payload, TIterativeActivity>(buildAction, chunkSize));
        #endregion
    }
}
